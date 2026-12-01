using System;
using System.Collections.Generic;
using System.Collections;
using System.Reflection;
using N3 = System.Numerics.Vector3;
using N4 = System.Numerics.Vector4;
using NQ = System.Numerics.Quaternion;
using UObj = UnityEngine.Object;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace AC_PenetrationImprovement;

internal sealed class ConfigurationManagerAttributes
{
    public int? Order;
    public string? Description;
    public bool? Browsable;
}

[BepInPlugin(GUID, PluginName, Version)]
public sealed class Plugin : BasePlugin
{
    // Keep the established GUID so existing BepInEx configuration continues to load.
    public const string GUID = "SVS_PImp.Aicomi";
    public const string PluginName = "AC_PenetrationImprovement";
    public const string Version = "1.0.0";
    const string LogPrefix = "[AC_PenetrationImprovement v" + Version + "]";

    static Plugin Instance = null!;
    static ManualLogSource LogSource = null!;
    const float PenisLength = 0.2f;
    const float FixedAddedLength = 0.04f;

    static ConfigEntry<bool> masterEnable = null!;
    static ConfigEntry<bool> vaginaEnable = null!;
    static ConfigEntry<bool> vaginaBending = null!;
    static ConfigEntry<float> vaginaBendingLimit = null!;
    static ConfigEntry<float> vaginaOffset = null!;
    static ConfigEntry<float> vaginaSize = null!;
    static ConfigEntry<bool> analEnable = null!;
    static ConfigEntry<bool> analBending = null!;
    static ConfigEntry<float> analBendingLimit = null!;
    static ConfigEntry<float> analOffset = null!;
    static ConfigEntry<float> analSize = null!;
    static ConfigEntry<bool> mouthEnable = null!;
    static ConfigEntry<bool> mouthBending = null!;
    static ConfigEntry<float> mouthBendingLimit = null!;
    static ConfigEntry<float> mouthOffset = null!;
    static ConfigEntry<float> mouthSize = null!;
    static ConfigEntry<bool> detailLogging = null!;
    static ConfigEntry<bool> animationDiagnosticLogging = null!;
    // Read-only animation identification: last SetData string arguments and deduplicated state signature.
    static readonly Dictionary<int, string> LastSetDataStrings = new();
    static readonly Dictionary<int, string> LastAnimationDiagnosticSignature = new();

    // Diagnostic-only deduplication: these records never influence region selection.
    // Current 3P animation key per LookAtPenis instance, learned from SetData arguments.
    // This remains separate from standard resource IDs to avoid changing existing 3P logic.
    static readonly Dictionary<int, string> AnimationByInstance = new();
    // Standard animation resource key from SetData (e.g. sou_m_04 / hou_m_12).
    // Kept separate from AnimationByInstance because ordinary animation keys are not 3P keys.
    static readonly Dictionary<int, string> AnimationResourceByInstance = new();
    // Last SetData AnimationListInfo object, retained for Looptype state lookup.
    static readonly Dictionary<int, object> AnimationMetadataByInstance = new();
    static readonly Dictionary<int, string> LastAxialLoopGateState = new();
    // Track LoopType per LookAtPenis instance so the 1 -> 0 boundary can be isolated.
    // The boundary frame runs native IK without the axial correction; correction resumes next frame.
    static readonly Dictionary<int, int> LastAxialLoopTypeByInstance = new();
    // The game-level HScene captured from ProcBase.Initialize; LoopType is read from its CtrlFlag.
    static object? CurrentHScene;
    static string LastObservedSceneBoundarySignature = string.Empty;
    // Last animation resource actually observed by LateUpdatePrefix. Used to isolate the first
    // native-IK frame when switching between axial-length animations (or entering/leaving them).
    static readonly Dictionary<int, string> LastObservedAnimationResourceByInstance = new();
    // User-confirmed animations that cause visible jumps; keys are runtime SetData resource IDs.
    const string SouM57NoRollIsolationAnimationKey = "sou_m_57"; // Diagnostic: skip only the standard local-Z zeroing constraint.
    const string MouthLengthAnimationKey = "tok_m_30"; // フェラオナニー
    const string HouM52LengthAnimationKey = "hou_m_52"; // hou_m_52: post-IK danTop absolute extension (ID 30)
    // These animations retain native Aicomi behavior; all plugin correction is skipped.
    static readonly HashSet<string> DisabledAnimationKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "hou_m_04",
        "hou_m_16",
        "hou_m_23"
    };
    static readonly HashSet<string> ExcludedAnimationKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "hou_m_12"  // ノーハンド先舐め (ID 12) remains fully excluded
    };
    // Per-frame post-IK ratio extension bookkeeping for tok_m_30. The unmodified native endpoint is
    // saved before extension and restored before the next frame to prevent compounding.
    static readonly HashSet<int> AxialLengthAppliedLogInstances = new();
    // Detail-only state transition deduplication for no-roll diagnostics.
    static readonly Dictionary<string, string> LastNoRollLogState = new();
    // Emits spatial context once per stable ambiguous-target configuration, not every frame.

    // One frame record per H.LookAtPenis instance. We never rewrite Aicomi's shared
    // resource table; ambiguous 3P aliases are deliberately left untouched.
    static readonly Dictionary<int, FrameState> Frames = new();
    static readonly Dictionary<int, FemaleBones> BoneCache = new();
    // LookAtPenis runs before the game's final FullBodyBipedIK pass for the affected pose.
    // Keep the native rotation here so it can be restored before that next pass, then apply
    // the cosmetic 180-degree shaft roll only after IKProcAgain has completed.
    static readonly Dictionary<int, Transform> LookAtDanBaseByInstance = new();
    static readonly Dictionary<int, PostIkAxialRollState> SouM41PostIkAxialRolls = new();
    // Liveness is tracked independently from animation resources.  A LookAtPenis component
    // can disappear for an action with no male actor while its static per-instance state stays
    // resident; that state must not be restored when a male actor later reappears.
    static readonly Dictionary<int, int> LastLookAtPrefixFrameByInstance = new();
    static readonly HashSet<int> NativeSettleRequiredLookAtInstances = new();
    // Test reference is fixed at local identity (x=0,y=0,z=0,w=1), not sampled on entry.
    // Rolling output remains in the bone's parent space and preserves native pointing.
    static readonly NQ SouM41DefaultAxialReference = new NQ(0f, 0f, 0f, 1f);
    // Configuration callbacks only enqueue work; Unity transforms are touched after IK.
    static volatile bool SouM41EnableStartPending;
    static readonly Dictionary<int, SouM41AxialReferenceState> SouM41AxialReferences = new();
    // Temporary sou_m_38 renderer replacements. The original mesh is restored on any
    // resource/scene transition so this visual-only fix cannot affect another pose.
    static readonly Dictionary<int, SouM38FrontClipDisplay> SouM38FrontClips = new();
    const string SouM41AxialRollAnimationKey = "sou_m_41";

    public override void Load()
    {
        Instance = this;
        LogSource = Log;
        BindConfig();

        var lookAtType = FindType("H.LookAtPenis");
        if (lookAtType == null)
        {
            LogSource.LogError(LogPrefix + " H.LookAtPenis not found; plugin was not patched.");
            return;
        }

        var lateUpdate = FindMethod(lookAtType, "LateUpdate", 0);
        if (lateUpdate == null)
        {
            LogSource.LogError(LogPrefix + " H.LookAtPenis.LateUpdate not found.");
            return;
        }

        var harmony = new Harmony(GUID + "." + Version);
        harmony.Patch(lateUpdate,
            prefix: new HarmonyMethod(typeof(Plugin), nameof(LateUpdatePrefix)),
            postfix: new HarmonyMethod(typeof(Plugin), nameof(LateUpdatePostfix)));

        // Apply the sou_m_41 cosmetic shaft roll only after the game's FinalIK manager has
        // consumed the unmodified male target transforms. If this hook is unavailable we
        // intentionally leave the roll disabled rather than moving the female Idle pose.
        var ikProcAgainType = FindType("ILLGAMES.Rigging.IKProcAgain");
        var ikProcAgainLateUpdate = ikProcAgainType == null ? null : FindMethod(ikProcAgainType, "LateUpdate", 0);
        if (ikProcAgainLateUpdate != null)
        {
            harmony.Patch(ikProcAgainLateUpdate,
                postfix: new HarmonyMethod(typeof(Plugin), nameof(SouM41PostIkAxialRollPostfix)));
        }
        else
        {
            LogSource.LogWarning(LogPrefix + "[SOU-M41-AXIAL-ROLL] IKProcAgain.LateUpdate was not found; sou_m_41 axial roll is disabled to preserve the female pose.");
        }

        // Do not subscribe to Unity SceneManager events here: on this IL2CPP runtime,
        // constructing UnityAction<T> delegates can throw MissingMethodException at Load().
        // Instead, scene boundaries are detected by polling a lightweight scene signature
        // at the start of LookAtPenis.LateUpdatePrefix; HScene.Dispose remains an immediate hook.
        LastObservedSceneBoundarySignature = GetSceneBoundarySignature();

        // Optional read-only animation/runtime diagnostics. The separate LoadLookAtPenis hook
        // below performs the actual 3P data normalization.
        PatchDiagnosticMethods(harmony, lookAtType, "SetInfo", nameof(DataMethodPostfix));
        PatchDiagnosticMethods(harmony, lookAtType, "SetData", nameof(DataMethodPostfix));
        PatchDiagnosticMethods(harmony, lookAtType, "Load", nameof(DataMethodPostfix));

        var hSceneType = FindType("H.HScene");
        var dispose = hSceneType == null ? null : FindMethod(hSceneType, "Dispose", 0);
        if (dispose != null)
            harmony.Patch(dispose, postfix: new HarmonyMethod(typeof(Plugin), nameof(HSceneDisposePostfix)));

        // AC_Ahegao's source confirms the authoritative game path: ProcBase._hScene.CtrlFlag.LoopType.
        // Capture the HScene directly from the game rather than searching AC_Ahegao's cached state.
        var procBaseType = FindType("H.ProcBase");
        int procInitializePatched = 0;
        if (procBaseType != null)
        {
            // Aicomi's IL2CPP interop surface does not expose ProcBase.Initialize as a
            // zero-argument overload in this runtime. Patch every instance overload by name
            // instead of requiring a specific parameter count.
            foreach (var procInitialize in procBaseType.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            {
                if (procInitialize.Name != "Initialize") continue;
                try
                {
                    harmony.Patch(procInitialize, postfix: new HarmonyMethod(typeof(Plugin), nameof(ProcBaseInitializePostfix)));
                    procInitializePatched++;
                }
                catch (Exception e)
                {
                    LogDetailWarning(LogPrefix + $"[AXIAL-LOOP-GATE] Could not patch Initialize overload {procInitialize}: {e.GetType().Name}: {e.Message}");
                }
            }
        }

        if (procInitializePatched == 0)
        {
            LogSource.LogWarning(LogPrefix + $"[AXIAL-LOOP-GATE] No H.ProcBase.Initialize overload could be patched; mouth LoopType gate will fail closed. ProcBaseType={procBaseType?.FullName ?? "<null>"}.");
        }

        // Port the original resource LoadList compatibility step to Aicomi's resource-loading
        // stage. The original game has no LookAtProc.LoadList here, so normalize the 3P
        // LookAt data immediately after Resource.LoadLookAtPenis prepares its asset table.
        var resourceType = FindType("H.HScene+Resource");
        MethodInfo? loadLookAtPenis = null;
        if (resourceType != null)
        {
            foreach (var method in resourceType.GetMethods(BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            {
                var ps = method.GetParameters();
                if (method.Name == "LoadLookAtPenis" && method.IsStatic && ps.Length == 2 && ps[0].ParameterType == typeof(string))
                {
                    loadLookAtPenis = method;
                    break;
                }
            }
        }
        if (loadLookAtPenis != null)
        {
            harmony.Patch(loadLookAtPenis, postfix: new HarmonyMethod(typeof(Plugin), nameof(LoadLookAtPenisPostfix)));
        }
        else
        {
            LogSource.LogWarning(LogPrefix + $"[3P] Resource.LoadLookAtPenis hook unavailable; original-style 3P normalization cannot run. ResourceType={resourceType?.FullName ?? "<null>"}.");
        }

        LogSource.LogInfo(LogPrefix + $" Loaded. Hooks: H.LookAtPenis.LateUpdate" +
            (dispose != null ? " + H.HScene.Dispose" : "") + (loadLookAtPenis != null ? " + H.HScene.Resource.LoadLookAtPenis" : "") + ".");
        LogSource.LogInfo(LogPrefix + "[ANIM-DIAG] scene=[" + SceneContext() + "] Read-only animation identification enabled=" + animationDiagnosticLogging.Value + "; look for [ANIM-DIAG][SETDATA] and [ANIM-DIAG][STATE]. sou_m_04 now uses the shared anal-derived ordinary vaginal correction; the previous native-vagina formula is retained in the source as a disabled legacy block; tok_m_30 retains dynamic-native-length mode for LoopType 0/1/2; hou_m_12 remains blacklisted; other correction behavior follows the existing correction formulas.");
    }

    // Include both the active Unity scene and all currently loaded scene names.
    // This is read-only and helps distinguish the game scene from the active H scene.
    static string SceneContext()
    {
        try
        {
            var active = SceneManager.GetActiveScene();
            var loaded = new List<string>();
            int count = SceneManager.sceneCount;
            for (int i = 0; i < count; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (scene.IsValid() && scene.isLoaded)
                    loaded.Add($"{scene.name}#{scene.buildIndex}");
            }
            return $"active={active.name}#{active.buildIndex};loaded=[{string.Join(",", loaded)}]";
        }
        catch (Exception e)
        {
            return "unavailable:" + e.GetType().Name;
        }
    }

    static bool DetailLogEnabled => detailLogging != null && detailLogging.Value;

    static void LogDetailInfo(string message)
    {
        if (DetailLogEnabled) LogSource.LogInfo(message);
    }

    static void LogDetailWarning(string message)
    {
        if (DetailLogEnabled) LogSource.LogWarning(message);
    }

    static string GetSceneBoundarySignature()
    {
        try
        {
            var active = SceneManager.GetActiveScene();
            var loadedHandles = new List<int>();
            int count = SceneManager.sceneCount;
            for (int i = 0; i < count; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (scene.IsValid() && scene.isLoaded) loadedHandles.Add(scene.handle);
            }
            loadedHandles.Sort();
            return $"active={active.handle}:{active.name}:{active.buildIndex};loaded={string.Join(",", loadedHandles)}";
        }
        catch (Exception e)
        {
            return "unavailable:" + e.GetType().Name;
        }
    }

    static bool CheckSceneBoundary()
    {
        string current = GetSceneBoundarySignature();
        if (string.IsNullOrEmpty(LastObservedSceneBoundarySignature))
        {
            LastObservedSceneBoundarySignature = current;
            return false;
        }
        if (string.Equals(current, LastObservedSceneBoundarySignature, StringComparison.Ordinal))
            return false;

        string previous = LastObservedSceneBoundarySignature;
        LastObservedSceneBoundarySignature = current;
        RestoreAndClearRuntimeState($"polled-scene-boundary:{previous}->{current}", true);
        return true;
    }

    static void PatchDiagnosticMethods(Harmony harmony, Type type, string methodName, string postfixName)
    {
        int patched = 0;
        foreach (var method in type.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
        {
            if (method.Name != methodName) continue;
            try
            {
                harmony.Patch(method, postfix: new HarmonyMethod(typeof(Plugin), postfixName));
                patched++;
            }
            catch (Exception e)
            {
                LogSource.LogWarning(LogPrefix + $"[HOOK] Could not patch {type.FullName}.{method.Name}: {e.GetType().Name}: {e.Message}");
            }
        }
    }

    static bool IsStandardAnimationResourceKey(string value)
    {
        // Match keys of the form abc_m_04 / hou_m_12, without matching 3p_m2f_m1_08.
        int marker = value.IndexOf("_m_", StringComparison.OrdinalIgnoreCase);
        if (marker <= 0 || marker + 3 >= value.Length) return false;
        for (int i = marker + 3; i < value.Length; i++)
            if (!char.IsDigit(value[i])) return false;
        return true;
    }

    // Harmony postfix shared by SetInfo, SetData overloads, and Load. Read-only.
    static void DataMethodPostfix(object __instance, object[] __args, MethodBase __originalMethod)
    {
        try
        {
            int id = ObjectKey(__instance);
            // Learn the animation key from the game's SetData call. This must run even
            // when diagnostic logging is disabled because animation 08 has no penis action.
            if (__originalMethod.Name == "SetData" && __args != null)
            {
                foreach (object? arg in __args)
                {
                    if (arg != null && arg.GetType().Name.IndexOf("AnimationListInfo", StringComparison.OrdinalIgnoreCase) >= 0)
                        AnimationMetadataByInstance[id] = arg;
                    if (arg is not string st) continue;

                    // Ordinary animation resources use keys such as sou_m_04 and hou_m_12.
                    // Record them in a dedicated map; do not feed them into the 3P-only map.
                    if (IsStandardAnimationResourceKey(st))
                    {
                        if (!AnimationResourceByInstance.TryGetValue(id, out string? oldResource) ||
                            !string.Equals(oldResource, st, StringComparison.OrdinalIgnoreCase))
                            SouM41AxialReferences.Remove(id);
                        AnimationResourceByInstance[id] = st;
                        AnimationByInstance.Remove(id);
                        if (detailLogging != null && detailLogging.Value)
                            LogSource.LogInfo(LogPrefix + $"[ANIMATION] Standard resource association instance={id} animation={st}.");
                    }

                    // Preserve the existing 3P association behavior independently.
                    if (st.StartsWith("3p_m2f_m1_", StringComparison.OrdinalIgnoreCase))
                    {
                        SouM41AxialReferences.Remove(id);
                        AnimationByInstance[id] = st;
                        AnimationResourceByInstance.Remove(id);
                        if (detailLogging != null && detailLogging.Value)
                            LogSource.LogInfo(LogPrefix + $"[ANIMATION] 3P association instance={id} animation={st}.");
                    }
                    else if (st.Contains('_') && !IsStandardAnimationResourceKey(st))
                    {
                        AnimationByInstance.Remove(id);
                    }
                }
            }
            if (__originalMethod.Name == "SetData" && animationDiagnosticLogging != null && animationDiagnosticLogging.Value)
            {
                var stringArgs = new List<string>();
                var metadataArgs = new List<string>();
                if (__args != null)
                {
                    for (int i = 0; i < __args.Length; i++)
                    {
                        object? arg = __args[i];
                        if (arg is string st) stringArgs.Add($"arg{i}=\"{st}\"");
                        if (arg != null && arg is not string)
                        {
                            string metadata = DescribeAnimationMetadata(arg);
                            if (metadata.Length > 0) metadataArgs.Add($"arg{i}:{arg.GetType().Name}#{ObjectKey(arg)}{{{metadata}}}");
                        }
                    }
                }
                string stringsText = stringArgs.Count == 0 ? "<none>" : string.Join("; ", stringArgs);
                string metadataText = metadataArgs.Count == 0 ? "<none>" : string.Join("; ", metadataArgs);
                int stateHash = Get(__instance, "_playStateHash") is int sh ? sh : int.MinValue;
                LogSource.LogInfo(LogPrefix + $"[ANIM-DIAG][SETDATA] instance={id} scene=[{SceneContext()}] method={__originalMethod.Name} playStateHash={stateHash} strings=[{stringsText}] metadata=[{metadataText}] current={DescribeData(Get(__instance, "_currentData"))}");
                LastSetDataStrings[id] = stringsText + " | metadata=" + metadataText;
            }
        }
        catch (Exception e)
        {
            LogSource.LogWarning(LogPrefix + $"[ANIMATION-ASSOCIATION] callback failed: {e.GetType().Name}: {e.Message}");
        }
    }


    // Aicomi equivalent of the original plugin's LookAtProc.LoadList hook.
    // The resource loader receives a table of animation assets; normalize only 3P assets.
    static void LoadLookAtPenisPostfix(object[] __args)
    {
        try
        {
            if (__args == null || __args.Length < 2 || __args[0] is not string path || __args[1] == null)
            {
                LogSource.LogWarning(LogPrefix + "[3P] LoadLookAtPenis received unexpected arguments; no normalization performed.");
                return;
            }

            // W駅弁's 00 data is split across sibling resource tables (for example,
            // 3p_m2f_00_01 and 3p_m2f_00_02). The canonical vaginal target may exist
            // only in one sibling table, while the ambiguous k_f_kosi02_01 entry lives
            // in another. Resolve the family first, then normalize the ambiguous entry.
            bool wStation00FamilyHasVagina = false;
            foreach (var familyPair in EnumerateReflected(__args[1]))
            {
                string familyKey = Get(familyPair, "Key")?.ToString() ?? "";
                if (!familyKey.StartsWith("3p_m2f_00_", StringComparison.OrdinalIgnoreCase)) continue;
                object? familyTable = Get(familyPair, "Value");
                if (familyTable == null) continue;
                foreach (var familyStatePair in EnumerateReflected(familyTable))
                {
                    object? familyData = Get(familyStatePair, "Value");
                    if (familyData == null) continue;
                    string familyTarget = Get(familyData, "LookAtNullName") as string ?? "";
                    if (familyTarget == "k_f_kokan_00")
                    {
                        wStation00FamilyHasVagina = true;
                        break;
                    }
                }
                if (wStation00FamilyHasVagina) break;
            }

            int assetsSeen = 0, entriesSeen = 0, targetRewrites = 0;
            foreach (var assetPair in EnumerateReflected(__args[1]))
            {
                string assetKey = Get(assetPair, "Key")?.ToString() ?? "<unknown>";
                if (!assetKey.StartsWith("3p_m2f_", StringComparison.OrdinalIgnoreCase)) continue;
                object? stateTable = Get(assetPair, "Value");
                if (stateTable == null) continue;

                var entries = new List<object>();
                bool containsAnal = false;
                bool containsVagina = false;
                foreach (var statePair in EnumerateReflected(stateTable))
                {
                    object? data = Get(statePair, "Value");
                    if (data == null) continue;
                    entries.Add(data);
                    entriesSeen++;
                    string target = Get(data, "LookAtNullName") as string ?? "";
                    // Match the original resource rule: containsAnal is set by an explicit
                    // canonical anal target anywhere in this asset's table, regardless of TopStick.
                    if (target == "k_f_ana_00") containsAnal = true;
                    if (target == "k_f_kokan_00") containsVagina = true;
                }

                // W駅弁 (animation 00) is represented by sibling keys such as
                // 3p_m2f_00_01 and 3p_m2f_00_02, not 3p_m2f_m1_00. Its vaginal target
                // can be in one sibling while k_f_kosi02_01 is in another, so use the
                // family-level confirmation gathered above. Only the ambiguous alias is
                // redirected; explicit canonical targets and all other animations retain
                // the previous implementation behavior.
                bool isWStation00 = assetKey.StartsWith("3p_m2f_00_", StringComparison.OrdinalIgnoreCase);
                bool forceAmbiguousToAnal = isWStation00 && wStation00FamilyHasVagina;

                int assetRewrites = 0, assetTopStick = 0;
                foreach (object data in entries)
                {
                    if (Get(data, "IsTopStick") is not bool topStick || !topStick) continue;
                    assetTopStick++;
                    string target = Get(data, "LookAtNullName") as string ?? "";
                    string? normalized = null;
                    if (target == "k_f_kosi02_03" ||
                        (target == "k_f_kosi02_01" && (containsAnal || forceAmbiguousToAnal)))
                        normalized = "k_f_ana_00";
                    else if (target == "k_f_kosi02_00" ||
                        (target == "k_f_kosi02_01" && !containsAnal && !forceAmbiguousToAnal))
                        normalized = "k_f_kokan_00";

                    bool changed = false;
                    if (normalized != null && normalized != target)
                    {
                        bool setterReportedSuccess = SetMember(data, "LookAtNullName", normalized);
                        string readBack = Get(data, "LookAtNullName") as string ?? "";
                        if (setterReportedSuccess && readBack == normalized)
                        {
                            targetRewrites++;
                            assetRewrites++;
                            changed = true;
                        }
                        else
                        {
                            LogSource.LogWarning(LogPrefix + $"[3P] Target rewrite did not persist: asset={assetKey}, old={target}, desired={normalized}, readBack={readBack}, type={data.GetType().FullName}.");
                        }
                    }

                    // Aicomi's MotionLookAtData does not expose the legacy
                    // CalcKind/OffsetKind/ShapeTarget/TargetChara/OffsetInfos members.
                    // Do not attempt writes to members absent from this game's data model:
                    // target normalization above is the supported operation here.
                    if (detailLogging.Value && changed)
                        LogSource.LogInfo(LogPrefix + $"[3P-ENTRY] asset={assetKey}; containsAnal={containsAnal}; topStick=true; target={target}->{normalized ?? target}; targetRewritePersisted=true.");
                }
                assetsSeen++;
                LogDetailInfo(LogPrefix + $"[3P-ASSET] asset={assetKey}; entries={entries.Count}; containsAnal={containsAnal}; containsVagina={containsVagina}; wStation00FamilyHasVagina={wStation00FamilyHasVagina}; wStation00Override={forceAmbiguousToAnal}; topStickEntries={assetTopStick}; targetRewrites={assetRewrites}.");
            }
            LogDetailInfo(LogPrefix + $"[3P-SUMMARY] path={path}; assets={assetsSeen}; entries={entriesSeen}; targetRewrites={targetRewrites}.");
            if (assetsSeen == 0)
                LogDetailInfo(LogPrefix + $"[3P] No 3p_m2f_ assets found in LoadLookAtPenis args. arg1Type={__args[1].GetType().FullName}; path={path}.");
        }
        catch (Exception e)
        {
            LogSource.LogWarning(LogPrefix + $"[3P] Resource normalization failed: {e}");
        }
    }

    static IEnumerable<object> EnumerateReflected(object? collection)
    {
        if (collection == null) yield break;
        object? enumerator = null;
        try
        {
            MethodInfo? getEnumerator = collection.GetType().GetMethod("GetEnumerator", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            enumerator = getEnumerator?.Invoke(collection, null);
            if (enumerator == null) yield break;
            MethodInfo? moveNext = enumerator.GetType().GetMethod("MoveNext", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (moveNext == null) yield break;
            while (moveNext.Invoke(enumerator, null) is bool moved && moved)
            {
                object? current = Get(enumerator, "Current");
                if (current != null) yield return current;
            }
        }
        finally
        {
            try { (enumerator as IDisposable)?.Dispose(); } catch { }
        }
    }

    static bool SetMember(object obj, string name, object value)
    {
        try
        {
            Type type = obj.GetType();
            FieldInfo? field = type.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (field != null && !field.IsInitOnly)
            {
                object converted = ConvertForMember(value, field.FieldType);
                field.SetValue(obj, converted);
                return true;
            }
            PropertyInfo? property = type.GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (property?.SetMethod != null)
            {
                object converted = ConvertForMember(value, property.PropertyType);
                property.SetValue(obj, converted);
                return true;
            }
        }
        catch (Exception e)
        {
            if (detailLogging != null && detailLogging.Value)
                LogSource.LogWarning(LogPrefix + $"[3P] SetMember {obj.GetType().Name}.{name} failed: {e.GetType().Name}: {e.Message}");
        }
        return false;
    }

    static object ConvertForMember(object value, Type targetType)
    {
        Type effectiveType = Nullable.GetUnderlyingType(targetType) ?? targetType;
        if (effectiveType.IsInstanceOfType(value)) return value;
        if (effectiveType.IsEnum) return Enum.ToObject(effectiveType, value);
        return Convert.ChangeType(value, effectiveType);
    }

    static void LogAnimationStateIfChanged(object instance, int id)
    {
        if (animationDiagnosticLogging == null || !animationDiagnosticLogging.Value) return;
        try
        {
            int hash = Get(instance, "_playStateHash") is int h ? h : int.MinValue;
            object? data = Get(instance, "_currentData");
            string animationKey = AnimationByInstance.TryGetValue(id, out string? key) ? key : "<unassociated>";
            string resourceKey = AnimationResourceByInstance.TryGetValue(id, out string? resource) ? resource : "<unassociated>";
            string setData = LastSetDataStrings.TryGetValue(id, out string? sd) ? sd : "<none-seen>";
            string table = DescribeTableEntryForCurrentHash(instance, hash);
            string signature = $"hash={hash};key3p={animationKey};resource={resourceKey};data={DescribeData(data)};setdata={setData};table={table}";
            if (LastAnimationDiagnosticSignature.TryGetValue(id, out string? previous) && previous == signature) return;
            LastAnimationDiagnosticSignature[id] = signature;
            LogSource.LogInfo(LogPrefix + $"[ANIM-DIAG][STATE] scene=[{SceneContext()}] instance={id} {signature}");
        }
        catch (Exception e)
        {
            LogSource.LogWarning(LogPrefix + $"[ANIM-DIAG] scene=[{SceneContext()}] state read failed instance={id}: {e.GetType().Name}: {e.Message}");
        }
    }

    static string DescribeTableEntryForCurrentHash(object instance, int hash)
    {
        object? table = Get(instance, "_table");
        if (table is not IEnumerable enumerable) return "<no-table>";
        try
        {
            foreach (object? entry in enumerable)
            {
                if (entry == null) continue;
                if (Get(entry, "Key") is not int key || key != hash) continue;
                object? value = Get(entry, "Value");
                return value == null ? "<null-value>" : DescribeData(value) + "; metadata=" + DescribeAnimationMetadata(value);
            }
            return "<hash-not-found>";
        }
        catch (Exception e) { return "<read-failed:" + e.GetType().Name + ">"; }
    }

    // Read only a small set of scalar fields/properties whose names suggest animation identity.
    static string DescribeAnimationMetadata(object obj)
    {
        var parts = new List<string>();
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        try
        {
            foreach (var field in obj.GetType().GetFields(flags))
            {
                if (!LooksLikeAnimationIdentityMember(field.Name)) continue;
                object? value = null;
                try { value = field.GetValue(obj); } catch { }
                string? scalar = ScalarText(value);
                if (scalar != null) parts.Add(field.Name + "=" + scalar);
                if (parts.Count >= 12) break;
            }
            if (parts.Count < 12)
            {
                foreach (var prop in obj.GetType().GetProperties(flags))
                {
                    if (!prop.CanRead || prop.GetIndexParameters().Length != 0 || !LooksLikeAnimationIdentityMember(prop.Name)) continue;
                    object? value = null;
                    try { value = prop.GetValue(obj); } catch { }
                    string? scalar = ScalarText(value);
                    if (scalar != null) parts.Add(prop.Name + "=" + scalar);
                    if (parts.Count >= 12) break;
                }
            }
        }
        catch { }
        return string.Join(",", parts);
    }

    static bool LooksLikeAnimationIdentityMember(string name)
    {
        string n = name.ToLowerInvariant();
        return n.Contains("anim") || n.Contains("motion") || n.Contains("clip") || n.Contains("name") ||
               n.Contains("hash") || n.Contains("state") || n.Contains("resource") || n == "id" || n.EndsWith("id");
    }

    static string? ScalarText(object? value)
    {
        if (value == null) return "null";
        if (value is string s) return "\"" + (s.Length > 120 ? s.Substring(0, 120) : s) + "\"";
        Type t = value.GetType();
        if (t.IsEnum || value is int || value is uint || value is long || value is short || value is byte || value is bool)
            return Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture);
        return null;
    }

    static string DescribeData(object? data)
    {
        if (data == null) return "null";
        object? nameObj = Get(data, "LookAtNullName");
        object? topObj = Get(data, "IsTopStick");
        object? manualObj = Get(data, "IsManual");
        object? femaleObj = Get(data, "NumFemale");
        if (nameObj == null && topObj == null && manualObj == null && femaleObj == null) return "<not-motion-data>";
        return $"{data.GetType().Name}#{ObjectKey(data)}(target={nameObj ?? ""},top={topObj ?? "?"},manual={manualObj ?? "?"},numFemale={femaleObj ?? "?"})";
    }

    static string TransformTag(Transform? tr)
    {
        if (tr == null) return "null";
        return $"{tr.name}#{ObjectKey(tr)}";
    }

    static void BindConfig()
    {
        masterEnable = Instance.Config.Bind("General", "Enable Plugin", true,
            new ConfigDescription("Enable or disable all plugin corrections.", null, new ConfigurationManagerAttributes { Order = 1000 }));
        SouM41EnableStartPending = masterEnable.Value;
        masterEnable.SettingChanged += (_, __) =>
        {
            SouM41EnableStartPending = masterEnable.Value;
        };

        vaginaEnable = Instance.Config.Bind("Vagina Penetration", "Enable", true,
            new ConfigDescription("Process only explicitly identified vaginal targets.", null, new ConfigurationManagerAttributes { Order = 100 }));
        vaginaBending = Instance.Config.Bind("Vagina Penetration", "Bending Mechanics", true,
            new ConfigDescription("Apply shaft bending correction.", null, new ConfigurationManagerAttributes { Order = 90 }));
        vaginaBendingLimit = Instance.Config.Bind("Vagina Penetration", "Bending Angle Limit", 40f,
            new ConfigDescription("Maximum absolute danTop bending correction angle in degrees (symmetric +/- limit). Applies to vaginal targets only and can be adjusted during gameplay.", new AcceptableValueRange<float>(0f, 90f), new ConfigurationManagerAttributes { Order = 85 }));
        vaginaOffset = Instance.Config.Bind("Vagina Penetration", "Fine Tune", 0.00f,
            new ConfigDescription("vaginal target offset.", new AcceptableValueRange<float>(-0.1f, 0.4f), new ConfigurationManagerAttributes { Order = 80 }));
        vaginaSize = Instance.Config.Bind("Vagina Penetration", "Penis Size", 1.0f,
            new ConfigDescription("Tip scale multiplier.", new AcceptableValueRange<float>(0.5f, 2f), new ConfigurationManagerAttributes { Order = 70 }));

        analEnable = Instance.Config.Bind("Anal Penetration", "Enable", true,
            new ConfigDescription("Process anal targets after original-style 3P resource normalization.", null, new ConfigurationManagerAttributes { Order = 100 }));
        analBending = Instance.Config.Bind("Anal Penetration", "Bending Mechanics", true,
            new ConfigDescription("Apply the shaft anal shaft bending correction.", null, new ConfigurationManagerAttributes { Order = 90 }));
        analBendingLimit = Instance.Config.Bind("Anal Penetration", "Bending Angle Limit", 20f,
            new ConfigDescription("Maximum absolute danTop bending correction angle in degrees (symmetric +/- limit). Applies to anal targets only and can be adjusted during gameplay.", new AcceptableValueRange<float>(0f, 90f), new ConfigurationManagerAttributes { Order = 85 }));
        analOffset = Instance.Config.Bind("Anal Penetration", "Fine Tune", 0.0f,
            new ConfigDescription("anal target offset.", new AcceptableValueRange<float>(-0.1f, 0.1f), new ConfigurationManagerAttributes { Order = 80 }));
        analSize = Instance.Config.Bind("Anal Penetration", "Penis Size", 1.0f,
            new ConfigDescription("Tip scale multiplier.", new AcceptableValueRange<float>(0.5f, 2f), new ConfigurationManagerAttributes { Order = 70 }));

        mouthEnable = Instance.Config.Bind("Mouth Penetration", "Enable", true,
            new ConfigDescription("Process explicitly identified mouth targets.", null, new ConfigurationManagerAttributes { Order = 100 }));
        mouthBending = Instance.Config.Bind("Mouth Penetration", "Bending Mechanics", true,
            new ConfigDescription("Apply mouth alignment correction.", null, new ConfigurationManagerAttributes { Order = 90 }));
        mouthBendingLimit = Instance.Config.Bind("Mouth Penetration", "Bending Angle Limit", 20f,
            new ConfigDescription("Maximum absolute danTop bending correction angle in degrees (symmetric +/- limit). Applies to mouth targets only and can be adjusted during gameplay.", new AcceptableValueRange<float>(0f, 90f), new ConfigurationManagerAttributes { Order = 85 }));
        mouthOffset = Instance.Config.Bind("Mouth Penetration", "Fine Tune", 0.0f,
            new ConfigDescription("mouth target offset.", new AcceptableValueRange<float>(-0.1f, 0.1f), new ConfigurationManagerAttributes { Order = 80 }));
        mouthSize = Instance.Config.Bind("Mouth Penetration", "Penis Size", 0.87f,
            new ConfigDescription("Tip scale multiplier shared by mouth actions, including hou_m_52.", new AcceptableValueRange<float>(0.5f, 2f), new ConfigurationManagerAttributes { Order = 70 }));
        detailLogging = Instance.Config.Bind("Debugging", "Detail Logging", false,
            new ConfigDescription("Log target classification and skipped ambiguous aliases."));
        animationDiagnosticLogging = Instance.Config.Bind("Debugging", "Animation ID Diagnostic", false,
            new ConfigDescription("Optional read-only logging of animation IDs and runtime state changes. Enable only when diagnosing animation recognition."));
    }

    static bool IsAxialLengthAnimationKey(string? resourceKey)
    {
        return !string.IsNullOrEmpty(resourceKey) &&
            (resourceKey.Equals(MouthLengthAnimationKey, StringComparison.OrdinalIgnoreCase) ||
             resourceKey.Equals("sou_m_38", StringComparison.OrdinalIgnoreCase));
    }

    static void LateUpdatePrefix(object __instance)
    {
        try
        {
            if (CheckSceneBoundary())
            {
                LogDetailInfo(LogPrefix + "[RESTORE] Scene boundary detected by polling; restored/cleared plugin frame state and skipped correction for this boundary frame.");
                return;
            }
            int id = ObjectKey(__instance);
            var currentDanBase = Get<Transform>(__instance, "_danBase");
            int currentFrame = Time.frameCount;
            bool frameGap = LastLookAtPrefixFrameByInstance.TryGetValue(id, out int previousPrefixFrame) &&
                currentFrame - previousPrefixFrame > 1;
            bool identityChanged = HasDormantLookAtTransformIdentity(id, currentDanBase);
            bool nativeSettleRequired = NativeSettleRequiredLookAtInstances.Remove(id);

            // Fallback for cases where IKProcAgain did not run while the male actor was absent.
            // Crucially, discard rather than restore: the saved Quaternion belongs to the old
            // physical pose and is exactly what must not be written onto the returning actor.
            if (frameGap || identityChanged || nativeSettleRequired)
            {
                string reason = frameGap ? $"prefix-frame-gap:{previousPrefixFrame}->{currentFrame}" :
                    identityChanged ? "danBase-identity-changed" : "previous-dormant-cleanup";
                DiscardDormantLookAtState(id, reason, restoreNativePose: false);
                LastLookAtPrefixFrameByInstance[id] = currentFrame;
                if (currentDanBase != null)
                    LookAtDanBaseByInstance[id] = currentDanBase;
                LogDetailInfo(LogPrefix + $"[DORMANT-LOOKAT] instance={id}; reason={reason}; stateDiscardedWithoutRestore=True; nativeOnlyFrame=True.");
                return;
            }

            RestoreSouM41PostIkAxialRoll(id, "before-native-LookAtPenis");
            if (currentDanBase != null)
                LookAtDanBaseByInstance[id] = currentDanBase;
            else
                LookAtDanBaseByInstance.Remove(id);
            LastLookAtPrefixFrameByInstance[id] = currentFrame;
            LogAnimationStateIfChanged(__instance, id);
            RestorePreviousMalePose(__instance, id);
            Frames.Remove(id);

            if (!AnimationResourceByInstance.TryGetValue(id, out string? clipResource) ||
                !clipResource.Equals("sou_m_38", StringComparison.OrdinalIgnoreCase))
                StopSouM38FrontClip(id, "resource-not-sou_m_38");

            // SetData can publish the next resource before the native IK endpoint has caught up.
            // If we immediately apply the next animation's multiplier, the first frame may use
            // the previous animation's native shaft length as its baseline. Restore the old frame
            // above, then allow one full native-only frame whenever either side of a resource
            // transition is one of our axial-length animations.
            if (AnimationResourceByInstance.TryGetValue(id, out string? observedResource))
            {
                bool hadPreviousResource = LastObservedAnimationResourceByInstance.TryGetValue(id, out string? previousResource);
                bool resourceChanged = hadPreviousResource &&
                    !string.Equals(previousResource, observedResource, StringComparison.OrdinalIgnoreCase);
                bool axialBoundary = resourceChanged &&
                    (IsAxialLengthAnimationKey(previousResource) || IsAxialLengthAnimationKey(observedResource));
                bool souM41Entry = resourceChanged &&
                    observedResource.Equals(SouM41AxialRollAnimationKey, StringComparison.OrdinalIgnoreCase);
                LastObservedAnimationResourceByInstance[id] = observedResource;

                if (resourceChanged)
                    SouM41AxialReferences.Remove(id);

                // Entering sou_m_41 must run its ordinary branch before the visible reference
                // is captured, including its normal local-Z constraint when a target is active.
                if (axialBoundary && !souM41Entry)
                {
                    LastAxialLoopTypeByInstance.Remove(id);
                    LastAxialLoopGateState.Remove(id);
                    AxialLengthAppliedLogInstances.Remove(id);
                    LogDetailInfo(LogPrefix + $"[ANIMATION-TRANSITION] instance={id}; from={previousResource}; to={observedResource}; skipCorrectionFrame=True; previousFrameRestored=True; reason=native-IK-settling.");
                    return;
                }

            }

            if (!AnimationResourceByInstance.TryGetValue(id, out string? souM41Resource) ||
                !souM41Resource.Equals(SouM41AxialRollAnimationKey, StringComparison.OrdinalIgnoreCase))
                SouM41AxialReferences.Remove(id);

            if (!masterEnable.Value)
            {
                StopSouM38FrontClip(id, "master-disabled");
                AxialLengthAppliedLogInstances.Remove(id);
                return;
            }

            // Two animation-specific modes share the same post-native-IK axial multiplier.
            // Each mode obeys its own existing region Enable toggle. The native IK target is
            // never moved; the native endpoint is restored before the next frame to avoid compounding.
            if (AnimationResourceByInstance.TryGetValue(id, out string? resourceKey))
            {
                if (DisabledAnimationKeys.Contains(resourceKey))
                {
                    AxialLengthAppliedLogInstances.Remove(id);
                    Frames[id] = new FrameState
                    {
                        Valid = true,
                        Prepared = true,
                        BlacklistNoRollOnly = true,
                        TargetName = resourceKey,
                        DataName = resourceKey,
                        DanBase = Get<Transform>(__instance, "_danBase"),
                        DanTop = Get<Transform>(__instance, "_danTop")
                    };
                    LogNoRollStateChange(id, "ANIMATION-BLACKLIST", resourceKey,
                        $"Skip all plugin correction for {resourceKey}; native animation/IK remains active; postfix local-Z constraint only.");
                    return;
                }
                // tok_m_30 LoopType 0/1/2 all use the same dynamic max(nativeLength,
                // base-to-female-head) baseline. Route them through the exact same post-IK
                // extension path; do not let LoopType 1/2 fall through to the ratio-only path.
                if (resourceKey.Equals(MouthLengthAnimationKey, StringComparison.OrdinalIgnoreCase))
                {
                    bool tokLoopFound = TryGetCurrentLoopType(__instance, id, out int tokLoopType, out string tokLoopSource);
                    bool tokLoopAllowed = tokLoopFound && tokLoopType >= 0 && tokLoopType <= 2;
                    if (tokLoopAllowed)
                    {
                        if (!mouthEnable.Value)
                        {
                            if (detailLogging.Value)
                                LogSource.LogInfo(LogPrefix + $"[TOK-M30-GATE] instance={id}; looptype={tokLoopType}; source={tokLoopSource}; mouthEnable=False; native pose unchanged.");
                            return;
                        }
                        PrepareHouM52ExtensionFrame(__instance, id, resourceKey);
                        if (detailLogging.Value)
                            LogSource.LogInfo(LogPrefix + $"[TOK-M30-GATE] instance={id}; looptype={tokLoopType}; source={tokLoopSource}; mouthEnable=True; addedLength={FixedAddedLength:F3}; mode=dynamic-native-length.");
                        return;
                    }
                    if (detailLogging.Value)
                        LogSource.LogInfo(LogPrefix + $"[TOK-M30-GATE] instance={id}; looptype={(tokLoopFound ? tokLoopType.ToString() : "unavailable")}; source={tokLoopSource}; allowed=False; fallback=existing-path.");
                }

                // sou_m_38 uses the original sou_m_79 post-native-IK dynamic-baseline extension.
                // This special path is allowed ONLY when the active data is TopStick and its
                // resolved LookAtNullName is the vaginal target. Non-vaginal targets fall
                // through to the normal region-specific correction path.
                if (resourceKey.Equals("sou_m_38", StringComparison.OrdinalIgnoreCase))
                {
                    object? souData = Get(__instance, "_currentData");
                    if (souData == null || Get(souData, "IsTopStick") is not bool souTopStick || !souTopStick)
                    {
                        StopSouM38FrontClip(id, "not-top-stick");
                        if (detailLogging.Value)
                            LogSource.LogInfo(LogPrefix + $"[SOU-M38-GATE] instance={id}; IsTopStick=FalseOrUnavailable; special extension skipped.");
                        return;
                    }

                    string souRawTarget = Get(souData, "LookAtNullName") as string ?? "";
                    string souTargetName = ClassifyTarget(souRawTarget);
                    if (souTargetName == "k_f_kokan_00")
                    {
                        if (AnimationByInstance.TryGetValue(id, out string? souAnimationKey) &&
                            souAnimationKey.Equals("3p_m2f_m1_08", StringComparison.OrdinalIgnoreCase))
                        {
                            StopSouM38FrontClip(id, "3p-no-penis-action");
                            if (detailLogging.Value)
                                LogSource.LogInfo(LogPrefix + $"[SOU-M38-GATE] instance={id}; animation={souAnimationKey}; no penis action; extension skipped.");
                            return;
                        }

                        if (!vaginaEnable.Value)
                        {
                            StopSouM38FrontClip(id, "vagina-disabled");
                            if (detailLogging.Value)
                                LogSource.LogInfo(LogPrefix + $"[SOU-M38-GATE] instance={id}; target={souRawTarget}; vaginaEnable=False; native IK unchanged.");
                            return;
                        }

                        if (!PrepareSouM38ExtensionFrame(__instance, id, resourceKey))
                        {
                            StopSouM38FrontClip(id, "male-or-female-bone-unavailable");
                            return;
                        }
                        if (detailLogging.Value)
                            LogSource.LogInfo(LogPrefix + $"[SOU-M38-GATE] instance={id}; target={souRawTarget}; resolved={souTargetName}; IsTopStick=True; vaginaEnable=True; addedLength={FixedAddedLength:F3}; tipSize={vaginaSize.Value:F3}; reference=k_f_kokan_00; mode=post-IK-dynamic-baseline-additive.");
                        return;
                    }
                    StopSouM38FrontClip(id, "non-vaginal-target");
                    if (detailLogging.Value)
                        LogSource.LogInfo(LogPrefix + $"[SOU-M38-GATE] instance={id}; target={souRawTarget}; resolved={souTargetName}; special vaginal extension not used; fall through to ordinary region correction.");
                }

                // hou_m_52 uses the dynamic native-length baseline for LoopType 0/1/2.
                // Other LoopTypes deliberately fall through to the previous implementation path.
                if (resourceKey.Equals(HouM52LengthAnimationKey, StringComparison.OrdinalIgnoreCase))
                {
                    bool loopTypeFound = TryGetCurrentLoopType(__instance, id, out int houLoopType, out string houLoopSource);
                    // Special case: hou_m_52 LoopType=-1 uses the same post-IK extension
                    // only while the female Animator's CURRENT clips include S_Orgasm_IN or
                    // M_Orgasm_IN. Contains() intentionally also matches suffixed variants
                    // such as S_Orgasm_IN_A / M_Orgasm_IN_A seen in the runtime clip log.
                    bool orgasmInClipMatch = false;
                    string orgasmInClipNames = "<not-checked>";
                    if (loopTypeFound && houLoopType == -1)
                        orgasmInClipMatch = HasSexOneOrgasmInCurrentClip(out orgasmInClipNames);
                    bool houLoopTypeAllowed = loopTypeFound &&
                        ((houLoopType >= 0 && houLoopType <= 2) ||
                         (houLoopType == -1 && orgasmInClipMatch));
                    if (houLoopTypeAllowed)
                    {
                        // The shared Mouth Penetration Enable toggle gates the hou_m_52
                        // post-IK extension too. When disabled, leave this scene's native
                        // pose untouched rather than falling through to another correction path.
                        if (!mouthEnable.Value)
                        {
                            if (detailLogging.Value)
                                LogSource.LogInfo(LogPrefix + $"[HOU-M52-GATE] instance={id}; looptype={houLoopType}; mouthEnable=False; native pose unchanged.");
                            return;
                        }
                        PrepareHouM52ExtensionFrame(__instance, id, resourceKey);
                        if (detailLogging.Value)
                            LogSource.LogInfo(LogPrefix + $"[HOU-M52-GATE] instance={id}; looptype={houLoopType}; source={houLoopSource}; orgasmInClipMatch={orgasmInClipMatch}; clips={orgasmInClipNames}; mouthEnable=True; addedLength={FixedAddedLength:F3}; tipSize={mouthSize.Value:F3}; mode=post-IK-additive.");
                        return;
                    }
                    if (detailLogging.Value)
                        LogSource.LogInfo(LogPrefix + $"[HOU-M52-GATE] instance={id}; looptype={(loopTypeFound ? houLoopType.ToString() : "unavailable")}; source={houLoopSource}; orgasmInClipMatch={orgasmInClipMatch}; clips={orgasmInClipNames}; allowed=False; fallback=previous implementation-path.");
                }

                bool mouthLengthAnimation = resourceKey.Equals(MouthLengthAnimationKey, StringComparison.OrdinalIgnoreCase);
                if (!mouthLengthAnimation)
                {
                    LastAxialLoopTypeByInstance.Remove(id);
                    LastAxialLoopGateState.Remove(id);
                }
                if (mouthLengthAnimation)
                {
                    bool loopTypeFound = TryGetCurrentLoopType(__instance, id, out int loopType, out string loopSource);
                    // tok_m_30 LoopType 0/1/2 normally returned through dynamic-native-length above.
                    bool loopTypeAllowed = loopTypeFound && loopType >= 0 && loopType <= 2;
                    bool loopTransition = false;
                    int previousLoopType = int.MinValue;
                    if (loopTypeFound)
                    {
                        // Keep the last known value across a transient read failure. If the
                        // loop changed while unavailable, the next successful read still
                        // detects the boundary and gets a native-only settling frame.
                        if (LastAxialLoopTypeByInstance.TryGetValue(id, out previousLoopType))
                            loopTransition = previousLoopType != loopType;
                        LastAxialLoopTypeByInstance[id] = loopType;
                    }
                    string gateState = loopTypeFound
                        ? $"looptype={loopType};source={loopSource};allowed={loopTypeAllowed}"
                        : "looptype=unavailable;allowed=False";
                    if (!LastAxialLoopGateState.TryGetValue(id, out string? previousGateState) || previousGateState != gateState)
                    {
                        LastAxialLoopGateState[id] = gateState;
                        LogDetailInfo(LogPrefix + $"[AXIAL-LOOP-GATE] instance={id}; animation={resourceKey}; {gateState}.");
                    }
                    if (!loopTypeAllowed)
                    {
                        AxialLengthAppliedLogInstances.Remove(id);
                        // Unknown/unavailable/other LoopTypes fail closed for tok_m_30.
                        return;
                    }
                    if (loopTransition)
                    {
                        // The previous FrameState has already been restored and removed at the
                        // start of this prefix. Give every axial loop boundary one native-only frame.
                        AxialLengthAppliedLogInstances.Remove(id);
                        LogDetailInfo(LogPrefix + $"[AXIAL-LOOP-TRANSITION] instance={id}; animation={resourceKey}; transition={previousLoopType}->{loopType}; skipCorrectionFrame=True; nativePoseRestored=True.");
                        return;
                    }
                    bool regionEnabled = mouthEnable.Value;
                    string regionName = "Mouth Penetration";
                    if (!regionEnabled)
                    {
                        if (AxialLengthAppliedLogInstances.Remove(id) || DetailLogEnabled)
                            LogDetailInfo(LogPrefix + $"[ANIMATION-LENGTH] Skip animation={resourceKey}; {regionName} > Enable is false; native animation/IK remains active.");
                        return;
                    }
                    PrepareAxialLengthFrame(__instance, id, resourceKey);
                    return;
                }

                if (AxialLengthAppliedLogInstances.Remove(id))
                    LogDetailInfo(LogPrefix + $"[ANIMATION-LENGTH] Leave length-multiplier mode; clear per-frame state for instance={id}, nextAnimation={resourceKey}.");
            }

            // ノーハンド先舐め remains excluded. Its native animation/IK continues normally.
            if (AnimationResourceByInstance.TryGetValue(id, out string? excludedKey) &&
                ExcludedAnimationKeys.Contains(excludedKey))
            {
                Frames[id] = new FrameState
                {
                    Valid = true,
                    Prepared = true,
                    BlacklistNoRollOnly = true,
                    TargetName = excludedKey,
                    DataName = excludedKey,
                    DanBase = Get<Transform>(__instance, "_danBase"),
                    DanTop = Get<Transform>(__instance, "_danTop")
                };
                LogDetailInfo(LogPrefix + $"[ANIMATION-BLACKLIST] Skip plugin correction for {excludedKey} (instance={id}); native animation/IK remains active; postfix local-Z constraint only.");
                return;
            }

            // 3P animation 08 is 胸揉み＋手マン: it has no penis action, so do not
            // apply any penetration correction even if a stale/secondary target exists.
            if (AnimationByInstance.TryGetValue(id, out string? animationKey) &&
                animationKey.Equals("3p_m2f_m1_08", StringComparison.OrdinalIgnoreCase))
            {
                if (detailLogging.Value)
                    LogSource.LogInfo(LogPrefix + $" Skip {animationKey}: no penis action in 胸揉み＋手マン.");
                return;
            }

            object? data = Get(__instance, "_currentData");
            if (data == null || Get(data, "IsTopStick") is not bool topStick || !topStick)
                return;

            string rawName = Get(data, "LookAtNullName") as string ?? "";
            var target = Get<Transform>(__instance, "_lookAtNullT");
            var danBase = Get<Transform>(__instance, "_danBase");
            var danTop = Get<Transform>(__instance, "_danTop");
            if (target == null || danBase == null || danTop == null) return;

            string targetName = ClassifyTarget(rawName);
            if (targetName == "ambiguous")
            {
                // The original-style resource normalization should have replaced this alias
                // before SetInfo/SetData copies it into _currentData. If it survives here,
                // report the failed handoff and skip rather than guess by spatial proximity.
                LogSource.LogWarning(LogPrefix + $"[3P] Runtime still has unnormalized target k_f_kosi02_01; resource rewrite did not reach instance={id}, animation={(AnimationByInstance.TryGetValue(id, out animationKey) ? animationKey : "?")}. Skipping this frame.");
                return;
            }
            if (targetName.Length == 0) return;

            // Animation 09 combines anal penetration with cunnilingus. It must only receive
            // penetration correction when the active top-stick target resolves to the anus.
            if (AnimationByInstance.TryGetValue(id, out animationKey) &&
                animationKey.Equals("3p_m2f_m1_09", StringComparison.OrdinalIgnoreCase) &&
                targetName != "k_f_ana_00")
            {
                if (detailLogging.Value)
                    LogSource.LogInfo(LogPrefix + $" Skip {animationKey} phase target='{rawName}' resolved='{targetName}'; this phase is not confirmed anal penetration.");
                return;
            }

            if (targetName == "k_f_kokan_00" && !vaginaEnable.Value) return;
            if (targetName == "k_f_ana_00" && !analEnable.Value) return;
            if (targetName == "k_f_head_00" && !mouthEnable.Value) return;

            var frame = new FrameState
            {
                Valid = true,
                TargetName = targetName,
                Target = target,
                OriginalTargetPosition = target.localPosition,
                OriginalTargetRotation = target.localRotation,
                DanBase = danBase,
                DanTop = danTop,
                DataName = rawName
            };

            // Register the frame before any temporary transform edits. If a later
            // reflection/bone operation throws, the postfix can still restore them.
            Frames[id] = frame;

            var female = GetFemaleBones(target, targetName);
            frame.Female = female;

            if (targetName == "k_f_kokan_00")
            {
                bool isLegacyVagina = AnimationResourceByInstance.TryGetValue(id, out string? vaginalResource) &&
                    vaginalResource.Equals("sou_m_33", StringComparison.OrdinalIgnoreCase);
                bool isSouM24 = AnimationResourceByInstance.TryGetValue(id, out vaginalResource) &&
                    vaginalResource.Equals("sou_m_24", StringComparison.OrdinalIgnoreCase);

                // sou_m_33 restores the previous native ordinary-vagina target baseline.
                if (isLegacyVagina)
                {
                    float nativeZ = -0.025f;
                    if (female.CfSAnal != null && female.CfJKokan != null)
                        nativeZ = 0.056f - 1.217f * Vector3.Distance(female.CfSAnal.position, female.CfJKokan.position);
                    target.localPosition = new Vector3(0f, -0.018f, nativeZ);
                }

                // sou_m_33 uses the legacy formula above; other vaginal animations use
                // the current anal-derived correction. sou_m_24 retains its +0.025f Z bias.
                if (female.Kokan01 != null)
                {
                    frame.Helper = female.Kokan01;
                    frame.HelperOriginalPosition = female.Kokan01.localPosition;
                    frame.HelperOriginalRotation = female.Kokan01.localRotation;
                    female.Kokan01.localPosition = target.localPosition;
                }

                float penetrationRaw = PenisLength - Vector3.Distance(target.position, danBase.position);
                frame.PenisOrientation = 1f - Mathf.Max(0f,
                    Vector3.Dot(danBase.parent != null ? danBase.parent.forward : danBase.forward, target.up));

                if (isLegacyVagina)
                {
                    // Restore the previous ordinary vaginal formula for sou_m_33.
                    float orientRaw = Vector3.Dot(target.right,
                        danTop.parent != null && danTop.parent.parent != null ? danTop.parent.parent.right : danTop.right);
                    frame.CharacterOrientation = QuantizedDot(orientRaw, 0.3f);
                    float multiDepth = Mathf.Clamp(penetrationRaw / 0.045f, 0f, 2f);
                    frame.PenetrationRate = Mathf.Clamp01(penetrationRaw / PenisLength);
                    target.localPosition += new Vector3(0f, 0.04f * multiDepth,
                        (vaginaOffset.Value - 0.03f + frame.CharacterOrientation * 0.02f * multiDepth) * frame.PenisOrientation)
                        * frame.PenetrationRate;
                }
                else
                {
                    // Current anal-derived vaginal correction. sou_m_24 retains its +0.025f Z bias.
                    float orientRaw = Vector3.Dot(target.right,
                        danBase.parent != null ? danBase.parent.right : danBase.right);
                    frame.CharacterOrientation = QuantizedDot(orientRaw, 0.3f);
                    frame.PenetrationRate = Mathf.Clamp01(penetrationRaw / 0.04f);
                    if (isSouM24)
                    {
                        target.localPosition += new Vector3(0f, 0.04f,
                            (vaginaOffset.Value + 0.025f + frame.CharacterOrientation * 0.0005f) * frame.PenisOrientation)
                            * frame.PenetrationRate;
                    }
                    else
                    {
                        target.localPosition += new Vector3(0f, 0.04f,
                            (vaginaOffset.Value + frame.CharacterOrientation * 0.0005f) * frame.PenisOrientation)
                            * frame.PenetrationRate;
                    }
                }
                frame.EntryWorld = target.position;
            }
            else if (targetName == "k_f_ana_00")
            {
                if (female.Ana01 != null)
                {
                    frame.Helper = female.Ana01;
                    frame.HelperOriginalPosition = female.Ana01.localPosition;
                    frame.HelperOriginalRotation = female.Ana01.localRotation;
                    female.Ana01.localPosition = target.localPosition;
                }

                float orientRaw = Vector3.Dot(target.right, danBase.parent != null ? danBase.parent.right : danBase.right);
                frame.CharacterOrientation = QuantizedDot(orientRaw, 0.3f);
                float penetrationRaw = PenisLength - Vector3.Distance(target.position, danBase.position);
                frame.PenetrationRate = Mathf.Clamp01(penetrationRaw / 0.04f);
                frame.PenisOrientation = 1f - Mathf.Max(0f,
                    Vector3.Dot(danBase.parent != null ? danBase.parent.forward : danBase.forward, target.up));
                target.localPosition += new Vector3(0f, 0.04f,
                    (analOffset.Value + frame.CharacterOrientation * 0.0005f) * frame.PenisOrientation)
                    * frame.PenetrationRate;
                frame.EntryWorld = target.position;
            }
            else if (targetName == "k_f_head_00")
            {
                if (female.Head03 != null)
                {
                    frame.Helper = female.Head03;
                    frame.HelperOriginalPosition = female.Head03.localPosition;
                    frame.HelperOriginalRotation = female.Head03.localRotation;
                    female.Head03.localPosition = target.localPosition;
                    female.Head03.localRotation = target.localRotation;
                }

                float deltaZ = PenisLength - Vector3.Distance(target.position, danBase.position);
                target.localPosition = new Vector3(0f, 0f, mouthOffset.Value + 0.04f);
                float faceDepth = female.Head03 != null
                    ? Vector3.Distance(target.position, female.Head03.position) + 0.01f
                    : 0.05f;
                faceDepth = Mathf.Max(0.001f, faceDepth);
                deltaZ = Mathf.Clamp(deltaZ, mouthOffset.Value, faceDepth);
                frame.PenetrationRate = Mathf.Clamp01(deltaZ / faceDepth);
                float deltaY = Mathf.Lerp(-0.01f, 0f, deltaZ / faceDepth);
                target.localPosition += new Vector3(0f, deltaY, faceDepth - deltaZ);
                frame.EntryWorld = target.position;
                frame.MouthFaceDepth = faceDepth;
            }

            frame.Prepared = true;
            Frames[id] = frame;
            if (detailLogging.Value)
                LogSource.LogInfo(LogPrefix + $" Prefix target={rawName}->{targetName}, rate={frame.PenetrationRate:F3}, orient={frame.CharacterOrientation:F0}.");
        }
        catch (Exception e)
        {
            LogSource.LogWarning(LogPrefix + $" Prefix failed safely: {e.GetType().Name}: {e.Message}");
        }
    }

    static void ProcBaseInitializePostfix(object __instance)
    {
        try
        {
            object? hScene = Get(__instance, "_hScene");
            if (hScene == null)
            {
                LogSource.LogWarning(LogPrefix + "[AXIAL-LOOP-GATE] ProcBase.Initialize completed but _hScene was null; direct LoopType source unavailable.");
                return;
            }

            CurrentHScene = hScene;
            object? ctrlFlag = Get(hScene, "CtrlFlag");
            object? rawLoopType = ctrlFlag == null ? null : Get(ctrlFlag, "LoopType");
            if (!TryConvertLoopType(rawLoopType, out _))
                LogSource.LogWarning(LogPrefix + $"[AXIAL-LOOP-GATE] Captured HScene but could not read CtrlFlag.LoopType yet; hSceneType={hScene.GetType().FullName}; ctrlFlagType={ctrlFlag?.GetType().FullName ?? "<null>"}.");
        }
        catch (Exception e)
        {
            LogSource.LogWarning(LogPrefix + $"[AXIAL-LOOP-GATE] ProcBase.Initialize capture failed safely: {e.GetType().Name}: {e.Message}");
        }
    }

    static bool TryGetCurrentLoopType(object instance, int id, out int loopType, out string source)
    {
        loopType = int.MinValue;
        source = "";
        try
        {
            // This mirrors AC_Ahegao's source exactly: _hScene.CtrlFlag.LoopType.
            // LoopType is a game-level H-scene state, not a per-LookAtPenis property.
            object? hScene = CurrentHScene;
            if (hScene == null)
            {
                source = "ProcBase._hScene unavailable";
                return false;
            }

            object? ctrlFlag = Get(hScene, "CtrlFlag");
            if (ctrlFlag == null)
            {
                source = "HScene.CtrlFlag unavailable";
                return false;
            }

            object? value = Get(ctrlFlag, "LoopType");
            if (!TryConvertLoopType(value, out loopType))
            {
                source = "HScene.CtrlFlag.LoopType unavailable";
                return false;
            }

            source = "ProcBase._hScene.CtrlFlag.LoopType";
            return true;
        }
        catch (Exception e)
        {
            source = "direct read failed: " + e.GetType().Name;
            loopType = int.MinValue;
            return false;
        }
    }

    static bool TryConvertLoopType(object? value, out int loopType)
    {
        loopType = int.MinValue;
        if (value == null) return false;
        try
        {
            if (value is Enum || value is IConvertible)
            {
                loopType = Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture);
                return true;
            }
        }
        catch { }
        return false;
    }

    static void PrepareHouM52ExtensionFrame(object instance, int id, string resourceKey)
    {
        try
        {
            // Resolve bones from the scene actor's Animator, not from H.LookAtPenis._danBase/_danTop.
            if (!FindSexZeroDanBones(out var danBase, out var danTop, out var animatorRoot) || danBase == null || danTop == null)
            {
                LogDetailWarning(LogPrefix + $"[HOU-M52] HScene->_hActorAll->HActor(Sex=0)->Animator bone lookup failed; instance={id}. No extension applied.");
                return;
            }

            // Resolve the female mouth bone from the Sex=1 actor on every native IK update.
            // If unavailable, keep the original male native-length behavior as a safe fallback.
            Transform? femaleHead = FindSexOneHeadBone(out var femaleAnimatorRoot);
            Frames[id] = new FrameState
            {
                Valid = true,
                Prepared = true,
                AxialLengthMode = true,
                HouM52AbsoluteExtensionMode = true,
                TargetName = resourceKey,
                DataName = resourceKey,
                DanBase = danBase,
                DanTop = danTop,
                FemaleHead = femaleHead
            };
            if (detailLogging.Value)
                LogSource.LogInfo(LogPrefix + $"[HOU-M52-ANIMATOR] instance={id}; maleSource=HScene->_hActorAll->HActor(Sex=0)->Animator; maleAnimator={animatorRoot}; danBase={danBase.name}#{danBase.GetInstanceID()}; danTop={danTop.name}#{danTop.GetInstanceID()}; femaleSource=HScene->_hActorAll->HActor(Sex=1)->Animator; femaleAnimator={femaleAnimatorRoot}; femaleHead={(femaleHead != null ? femaleHead.name + "#" + femaleHead.GetInstanceID() : "<unavailable>")};.");
        }
        catch (Exception e)
        {
            LogDetailWarning(LogPrefix + $"[HOU-M52] Animator bone lookup failed safely: {e.GetType().Name}: {e.Message}");
        }
    }

    static bool PrepareSouM38ExtensionFrame(object instance, int id, string resourceKey)
    {
        try
        {
            if (!FindSexZeroDanBones(out var danBase, out var danTop, out var animatorRoot) || danBase == null || danTop == null)
            {
                LogDetailWarning(LogPrefix + $"[SOU-M38] HScene->_hActorAll->HActor(Sex=0)->Animator bone lookup failed; instance={id}. No extension applied.");
                return false;
            }

            Transform? femaleKokan = FindSexOneKokanBone(out var femaleAnimatorRoot);
            Frames[id] = new FrameState
            {
                Valid = true,
                Prepared = true,
                AxialLengthMode = true,
                HouM52AbsoluteExtensionMode = true,
                SouM38VaginaExtensionMode = true,
                TargetName = resourceKey,
                DataName = resourceKey,
                DanBase = danBase,
                DanTop = danTop,
                FemaleKokan = femaleKokan
            };
            if (detailLogging.Value)
                LogSource.LogInfo(LogPrefix + $"[SOU-M38-ANIMATOR] instance={id}; maleSource=HScene->_hActorAll->HActor(Sex=0)->Animator; maleAnimator={animatorRoot}; danBase={danBase.name}#{danBase.GetInstanceID()}; danTop={danTop.name}#{danTop.GetInstanceID()}; femaleSource=HScene->_hActorAll->HActor(Sex=1)->Animator; femaleAnimator={femaleAnimatorRoot}; femaleKokan={(femaleKokan != null ? femaleKokan.name + "#" + femaleKokan.GetInstanceID() : "<unavailable>")};.");
            return true;
        }
        catch (Exception e)
        {
            LogDetailWarning(LogPrefix + $"[SOU-M38] Animator bone lookup failed safely: {e.GetType().Name}: {e.Message}");
            return false;
        }
    }

    // The original o_dankon renderer stays intact.  We only replace its current baked display
    // mesh while sou_m_38 has been post-IK extended past this frame's native endpoint.
    static GameObject? FindSouM38MaleHumanRoot(object lookAtPenis)
    {
        object? maleTarget = Get(lookAtPenis, "_maleTarget");
        object? body = maleTarget == null ? null : Get(maleTarget, "Body");
        object? human = body == null ? null : Get(body, "_human");
        if (human == null) return null;
        if (Get(human, "disposed") is bool disposed && disposed) return null;
        if (Get(human, "isReloading") is bool reloading && reloading) return null;
        if (human is Component humanComponent && humanComponent != null) return humanComponent.gameObject;
        return Get<GameObject>(human, "gameObject");
    }

    static void ApplySouM38FrontClip(object lookAtPenis, int id, Transform danBase, Transform danTop, Vector3 nativeTipWorld, Vector3 nativeAxisWorld)
    {
        try
        {
            GameObject? humanRoot = FindSouM38MaleHumanRoot(lookAtPenis);
            if (humanRoot == null)
            {
                StopSouM38FrontClip(id, "male-human-unavailable");
                return;
            }
            if (SouM38FrontClips.TryGetValue(id, out var existing) && !existing.Matches(humanRoot, danTop, danBase))
            {
                StopSouM38FrontClip(id, "renderer-bone-identity-changed");
                existing = null;
            }

            if (existing == null)
            {
                existing = SouM38FrontClipDisplay.Find(humanRoot, danTop, danBase);
                if (existing == null)
                {
                    if (detailLogging.Value)
                        LogSource.LogWarning(LogPrefix + $"[SOU-M38-FRONT-CLIP] No unique active o_dankon renderer found for instance={id}; native renderer left visible.");
                    return;
                }
                SouM38FrontClips[id] = existing;
            }

            existing.Apply(nativeTipWorld, nativeAxisWorld);
            if (detailLogging.Value)
                LogSource.LogInfo(LogPrefix + $"[SOU-M38-FRONT-CLIP] applied=True; instance={id}; plane={nativeTipWorld}; normal={nativeAxisWorld}; triangles={existing.TriangleCount}; timing=post-native-IK-after-extension.");
        }
        catch (Exception e)
        {
            StopSouM38FrontClip(id, "apply-failed");
            LogSource.LogWarning(LogPrefix + $"[SOU-M38-FRONT-CLIP] failed safely; instance={id}; original renderer restored; error={e.GetType().Name}: {e.Message}");
        }
    }

    static void StopSouM38FrontClip(int id, string reason)
    {
        if (!SouM38FrontClips.Remove(id, out var display)) return;
        try
        {
            display.Dispose();
            if (detailLogging.Value)
                LogSource.LogInfo(LogPrefix + $"[SOU-M38-FRONT-CLIP] released=True; instance={id}; reason={reason}.");
        }
        catch (Exception e)
        {
            LogSource.LogWarning(LogPrefix + $"[SOU-M38-FRONT-CLIP] release failed safely; instance={id}; reason={reason}; error={e.GetType().Name}: {e.Message}");
        }
    }

    static Transform? FindSexOneKokanBone(out string animatorRoot)
    {
        animatorRoot = "<unavailable>";
        try
        {
            object? scene = CurrentHScene;
            if (scene == null)
            {
                LogDetailWarning(LogPrefix + "[SOU-M38-ANIMATOR] Current HScene unavailable while resolving Sex=1 k_f_kokan_00.");
                return null;
            }
            object? actors = Get(scene, "_hActorAll");
            if (actors == null)
            {
                LogDetailWarning(LogPrefix + $"[SOU-M38-ANIMATOR] HScene._hActorAll unavailable; sceneType={scene.GetType().FullName}.");
                return null;
            }
            foreach (object actor in EnumerateReflected(actors))
            {
                object? sexValue = Get(actor, "Sex");
                if (sexValue == null || !TryConvertLoopType(sexValue, out int sex) || sex != 1)
                    continue;
                if (Get(actor, "Animator") is not Component animatorComponent || animatorComponent == null)
                {
                    LogDetailWarning(LogPrefix + $"[SOU-M38-ANIMATOR] Sex=1 HActor Animator unavailable; actorType={actor.GetType().FullName}.");
                    continue;
                }
                Transform? root = animatorComponent.transform;
                if (root == null) continue;
                Transform? kokan = FindDeep(root, "k_f_kokan_00");
                if (kokan != null)
                {
                    animatorRoot = root.name + "#" + root.GetInstanceID();
                    return kokan;
                }
                LogDetailWarning(LogPrefix + $"[SOU-M38-ANIMATOR] k_f_kokan_00 not found in Sex=1 Animator {root.name}#{root.GetInstanceID()}.");
            }
            LogDetailWarning(LogPrefix + "[SOU-M38-ANIMATOR] No Sex=1 HActor Animator contained k_f_kokan_00.");
            return null;
        }
        catch (Exception e)
        {
            LogDetailWarning(LogPrefix + $"[SOU-M38-ANIMATOR] k_f_kokan_00 lookup failed: {e.GetType().Name}: {e.Message}");
            return null;
        }
    }

    // Resolve cf_j_dan101_00 and cf_j_dan109_00 strictly from HScene -> _hActorAll -> HActor(Sex=0) -> Animator.
    static bool FindSexZeroDanBones(out Transform? danBase, out Transform? danTop, out string animatorRoot)
    {
        danBase = null;
        danTop = null;
        animatorRoot = "<unavailable>";
        try
        {
            object? scene = CurrentHScene;
            if (scene == null)
            {
                LogDetailWarning(LogPrefix + "[HOU-M52-ANIMATOR] Current HScene unavailable.");
                return false;
            }
            object? actors = Get(scene, "_hActorAll");
            if (actors == null)
            {
                LogDetailWarning(LogPrefix + $"[HOU-M52-ANIMATOR] HScene._hActorAll unavailable; sceneType={scene.GetType().FullName}.");
                return false;
            }
            foreach (object actor in EnumerateReflected(actors))
            {
                object? sexValue = Get(actor, "Sex");
                if (sexValue == null || !TryConvertLoopType(sexValue, out int sex) || sex != 0)
                    continue;
                // Animator lives in UnityEngine.AnimationModule, which is not bundled in
                // every Aicomi BuildKit reference set. Treat the reflected Animator as its
                // base Unity Component (available from CoreModule) to avoid a compile-time
                // dependency on the AnimationModule assembly.
                if (Get(actor, "Animator") is not Component animatorComponent || animatorComponent == null)
                {
                    LogDetailWarning(LogPrefix + $"[HOU-M52-ANIMATOR] Sex=0 HActor Animator unavailable; actorType={actor.GetType().FullName}.");
                    continue;
                }
                Transform? root = animatorComponent.transform;
                if (root == null) continue;
                Transform? foundBase = FindDeep(root, "cf_j_dan101_00");
                Transform? foundTop = FindDeep(root, "cf_j_dan109_00");
                if (foundBase != null && foundTop != null)
                {
                    danBase = foundBase;
                    danTop = foundTop;
                    animatorRoot = root.name + "#" + root.GetInstanceID();
                    return true;
                }
                if (foundBase != null || foundTop != null)
                    LogDetailWarning(LogPrefix + $"[HOU-M52-ANIMATOR] Incomplete male bone pair in one Animator; base={foundBase != null}; top={foundTop != null}; animator={root.name}#{root.GetInstanceID()}.");
            }
            LogDetailWarning(LogPrefix + "[HOU-M52-ANIMATOR] No Sex=0 HActor Animator contained both cf_j_dan101_00 and cf_j_dan109_00.");
            return false;
        }
        catch (Exception e)
        {
            LogDetailWarning(LogPrefix + $"[HOU-M52-ANIMATOR] Actor/Animator bone lookup failed: {e.GetType().Name}: {e.Message}");
            return false;
        }
    }

    // Check the current Animator clips on the female actor (HActor.Sex=1), across
    // all layers. Used by hou_m_52 LoopType=-1; matches orgasm-in clip names.
    // Contains() intentionally also matches suffixed variants.
    static bool HasSexOneOrgasmOrInsertCurrentClip(out string matchedClips)
    {
        matchedClips = "<unavailable>";
        try
        {
            object? scene = CurrentHScene;
            if (scene == null)
            {
                matchedClips = "HScene-unavailable";
                return false;
            }
            object? actors = Get(scene, "_hActorAll");
            if (actors == null)
            {
                matchedClips = "_hActorAll-unavailable";
                return false;
            }

            foreach (object actor in EnumerateReflected(actors))
            {
                object? sexValue = Get(actor, "Sex");
                if (sexValue == null || !TryConvertLoopType(sexValue, out int sex) || sex != 1)
                    continue;

                if (Get(actor, "Animator") is not Animator animator || animator == null)
                    continue;

                var hits = new List<string>();
                int layerCount = animator.layerCount;
                for (int layer = 0; layer < layerCount; layer++)
                {
                    var clips = animator.GetCurrentAnimatorClipInfo(layer);
                    foreach (var clipInfo in clips)
                    {
                        var clip = clipInfo.clip;
                        if (clip == null) continue;
                        string clipName = clip.name ?? string.Empty;
                        if (clipName.IndexOf("S_Orgasm_IN", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            clipName.IndexOf("M_Orgasm_IN", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            clipName.IndexOf("S_Insert", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            clipName.IndexOf("M_Insert", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            hits.Add($"L{layer}:{clipName}(weight={clipInfo.weight:F3})");
                        }
                    }
                }

                matchedClips = hits.Count > 0 ? string.Join(",", hits) : "no-matching-current-clip";
                return hits.Count > 0;
            }

            matchedClips = "Sex=1-actor-not-found";
            return false;
        }
        catch (Exception e)
        {
            LogDetailWarning(LogPrefix + $"[SOU-M79-ANIMATOR] Current clip lookup failed safely: {e.GetType().Name}: {e.Message}");
            return false;
        }
    }

    // Check the current Animator clips on the female actor (HActor.Sex=1), across
    // all layers. This is intentionally a read-only gate used only for hou_m_52 LoopType=-1.
    static bool HasSexOneOrgasmInCurrentClip(out string matchedClips)
    {
        matchedClips = "<unavailable>";
        try
        {
            object? scene = CurrentHScene;
            if (scene == null)
            {
                matchedClips = "HScene-unavailable";
                return false;
            }
            object? actors = Get(scene, "_hActorAll");
            if (actors == null)
            {
                matchedClips = "_hActorAll-unavailable";
                return false;
            }

            foreach (object actor in EnumerateReflected(actors))
            {
                object? sexValue = Get(actor, "Sex");
                if (sexValue == null || !TryConvertLoopType(sexValue, out int sex) || sex != 1)
                    continue;

                if (Get(actor, "Animator") is not Animator animator || animator == null)
                    continue;

                var hits = new List<string>();
                int layerCount = animator.layerCount;
                for (int layer = 0; layer < layerCount; layer++)
                {
                    var clips = animator.GetCurrentAnimatorClipInfo(layer);
                    foreach (var clipInfo in clips)
                    {
                        var clip = clipInfo.clip;
                        if (clip == null) continue;
                        string clipName = clip.name ?? string.Empty;
                        if (clipName.IndexOf("S_Orgasm_IN", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            clipName.IndexOf("M_Orgasm_IN", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            hits.Add($"L{layer}:{clipName}(weight={clipInfo.weight:F3})");
                        }
                    }
                }

                matchedClips = hits.Count > 0 ? string.Join(",", hits) : "no-matching-current-clip";
                return hits.Count > 0;
            }

            matchedClips = "Sex=1-actor-not-found";
            return false;
        }
        catch (Exception e)
        {
            matchedClips = $"clip-read-error:{e.GetType().Name}";
            if (detailLogging.Value)
                LogSource.LogWarning(LogPrefix + $"[HOU-M52-CLIP-GATE] Failed to read female current clips: {e.GetType().Name}: {e.Message}");
            return false;
        }
    }

    // Resolve k_f_head_00 strictly from HScene -> _hActorAll -> HActor(Sex=1) -> Animator.
    static Transform? FindSexOneHeadBone(out string animatorRoot)
    {
        animatorRoot = "<unavailable>";
        try
        {
            object? scene = CurrentHScene;
            if (scene == null)
            {
                LogDetailWarning(LogPrefix + "[HOU-M52-ANIMATOR] Current HScene unavailable while resolving Sex=1 head bone.");
                return null;
            }
            object? actors = Get(scene, "_hActorAll");
            if (actors == null)
            {
                LogDetailWarning(LogPrefix + $"[HOU-M52-ANIMATOR] HScene._hActorAll unavailable while resolving Sex=1 head; sceneType={scene.GetType().FullName}.");
                return null;
            }
            foreach (object actor in EnumerateReflected(actors))
            {
                object? sexValue = Get(actor, "Sex");
                if (sexValue == null || !TryConvertLoopType(sexValue, out int sex) || sex != 1)
                    continue;
                if (Get(actor, "Animator") is not Component animatorComponent || animatorComponent == null)
                {
                    LogDetailWarning(LogPrefix + $"[HOU-M52-ANIMATOR] Sex=1 HActor Animator unavailable; actorType={actor.GetType().FullName}.");
                    continue;
                }
                Transform? root = animatorComponent.transform;
                if (root == null) continue;
                Transform? head = FindDeep(root, "k_f_head_00");
                if (head != null)
                {
                    animatorRoot = root.name + "#" + root.GetInstanceID();
                    return head;
                }
                LogDetailWarning(LogPrefix + $"[HOU-M52-ANIMATOR] k_f_head_00 not found in Sex=1 Animator {root.name}#{root.GetInstanceID()}.");
            }
            LogDetailWarning(LogPrefix + "[HOU-M52-ANIMATOR] No Sex=1 HActor Animator contained k_f_head_00.");
            return null;
        }
        catch (Exception e)
        {
            LogDetailWarning(LogPrefix + $"[HOU-M52-ANIMATOR] Sex=1 head lookup failed: {e.GetType().Name}: {e.Message}");
            return null;
        }
    }

    // Any active D_ clip blocks stable axial holding. Matching remains case-sensitive.
    static bool HasSexOneCurrentClipAllowingSouM41Hold(out string clipSummary)
    {
        clipSummary = "<unavailable>";
        try
        {
            object? scene = CurrentHScene;
            if (scene == null)
            {
                clipSummary = "HScene-unavailable";
                return false;
            }

            object? actors = Get(scene, "_hActorAll");
            if (actors == null)
            {
                clipSummary = "_hActorAll-unavailable";
                return false;
            }

            foreach (object actor in EnumerateReflected(actors))
            {
                object? sexValue = Get(actor, "Sex");
                if (sexValue == null || !TryConvertLoopType(sexValue, out int sex) || sex != 1)
                    continue;

                if (Get(actor, "Animator") is not Animator animator || animator == null)
                {
                    clipSummary = "Sex=1-Animator-unavailable";
                    return false;
                }

                var clips = new List<string>();
                bool hasClip = false;
                bool hasDSeriesClip = false;
                for (int layer = 0; layer < animator.layerCount; layer++)
                {
                    foreach (var clipInfo in animator.GetCurrentAnimatorClipInfo(layer))
                    {
                        var clip = clipInfo.clip;
                        if (clip == null || clipInfo.weight <= 0.0001f) continue;
                        string clipName = clip.name ?? string.Empty;
                        hasClip = true;
                        bool isDSeries = clipName.IndexOf("D_", StringComparison.Ordinal) >= 0;
                        hasDSeriesClip |= isDSeries;
                        clips.Add($"L{layer}:{clipName}(weight={clipInfo.weight:F3};D_={isDSeries})");
                    }
                }

                clipSummary = clips.Count > 0 ? string.Join(",", clips) : "no-active-female-clip";
                return hasClip && !hasDSeriesClip;
            }

            clipSummary = "Sex=1-actor-not-found";
            return false;
        }
        catch (Exception e)
        {
            clipSummary = "clip-read-error:" + e.GetType().Name;
            LogDetailWarning(LogPrefix + $"[SOU-M41-AXIAL-ROLL] Female clip lookup failed safely: {e.GetType().Name}: {e.Message}");
            return false;
        }
    }


    static bool HasDormantLookAtTransformIdentity(int id, Transform? currentDanBase)
    {
        bool tracked = Frames.ContainsKey(id) || SouM41PostIkAxialRolls.ContainsKey(id) ||
            LookAtDanBaseByInstance.ContainsKey(id) || SouM38FrontClips.ContainsKey(id);
        if (!tracked) return false;
        if (currentDanBase == null) return true;

        if (Frames.TryGetValue(id, out var frame) &&
            (frame.DanBase == null || frame.DanBase.GetInstanceID() != currentDanBase.GetInstanceID()))
            return true;
        if (SouM41PostIkAxialRolls.TryGetValue(id, out var roll) &&
            (roll.DanBase == null || roll.DanBase.GetInstanceID() != currentDanBase.GetInstanceID()))
            return true;
        if (LookAtDanBaseByInstance.TryGetValue(id, out var cached) &&
            (cached == null || cached.GetInstanceID() != currentDanBase.GetInstanceID()))
            return true;
        return false;
    }

    // Removes state that belongs to a LookAtPenis instance which was absent.  When called
    // from the post-IK liveness sweep, restoration happens immediately while the old actor is
    // still inactive; when called on re-entry after a missed sweep, restoration is forbidden.
    static void DiscardDormantLookAtState(int id, string reason, bool restoreNativePose)
    {
        if (restoreNativePose && Frames.TryGetValue(id, out var frame))
            RestoreFrameState(frame, id, "dormant-cleanup:" + reason);
        if (restoreNativePose)
            RestoreSouM41PostIkAxialRoll(id, "dormant-cleanup:" + reason);

        Frames.Remove(id);
        BoneCache.Remove(id);
        LookAtDanBaseByInstance.Remove(id);
        SouM41PostIkAxialRolls.Remove(id);
        SouM41AxialReferences.Remove(id);
        StopSouM38FrontClip(id, "dormant-cleanup:" + reason);
        LastLookAtPrefixFrameByInstance.Remove(id);
        LastAxialLoopTypeByInstance.Remove(id);
        LastAxialLoopGateState.Remove(id);
        LastObservedAnimationResourceByInstance.Remove(id);
        AxialLengthAppliedLogInstances.Remove(id);
        LastSetDataStrings.Remove(id);
        LastAnimationDiagnosticSignature.Remove(id);
        string prefix = id.ToString() + ":";
        foreach (string key in new List<string>(LastNoRollLogState.Keys))
            if (key.StartsWith(prefix, StringComparison.Ordinal)) LastNoRollLogState.Remove(key);
    }

    static void CleanupDormantLookAtStatesAfterIk()
    {
        int currentFrame = Time.frameCount;
        var ids = new HashSet<int>(Frames.Keys);
        ids.UnionWith(SouM41PostIkAxialRolls.Keys);
        ids.UnionWith(LookAtDanBaseByInstance.Keys);
        ids.UnionWith(SouM38FrontClips.Keys);
        ids.UnionWith(LastLookAtPrefixFrameByInstance.Keys);
        foreach (int id in ids)
        {
            if (LastLookAtPrefixFrameByInstance.TryGetValue(id, out int seenFrame) && seenFrame == currentFrame)
                continue;
            DiscardDormantLookAtState(id, "not-seen-in-current-frame", restoreNativePose: true);
            NativeSettleRequiredLookAtInstances.Add(id);
            if (detailLogging.Value)
                LogSource.LogInfo(LogPrefix + $"[DORMANT-LOOKAT] instance={id}; detectedAfterIk=True; nativePoseRestored=True; stateCleared=True.");
        }
    }

    static NQ ToNumerics(Quaternion q) => new NQ(q.x, q.y, q.z, q.w);
    static Quaternion ToUnity(NQ q) => new Quaternion(q.X, q.Y, q.Z, q.W);

    static void SouM41PostIkAxialRollPostfix()
    {
        try
        {
            CleanupDormantLookAtStatesAfterIk();
            foreach (int id in new List<int>(SouM41AxialReferences.Keys))
                if (!AnimationResourceByInstance.TryGetValue(id, out string? resource) ||
                    !resource.Equals(SouM41AxialRollAnimationKey, StringComparison.OrdinalIgnoreCase))
                    SouM41AxialReferences.Remove(id);

            if (!masterEnable.Value)
            {
                SouM41AxialReferences.Clear();
                SouM41EnableStartPending = false;
                return;
            }

            // Sample the loop at the actual display-write point. No native-only skip frame:
            // the transition frame itself is aligned to the entry reference.
            bool loopKnown = TryGetCurrentLoopType(null!, 0, out int loopType, out _);
            bool enabledNow = SouM41EnableStartPending;
            SouM41EnableStartPending = false;
            bool enableAtMinusOne = enabledNow && loopKnown && loopType == -1;
            bool allowAxialCorrection = HasSexOneCurrentClipAllowingSouM41Hold(out _);
            int now = Time.frameCount;
            foreach (var pair in AnimationResourceByInstance)
            {
                int id = pair.Key;
                if (!pair.Value.Equals(SouM41AxialRollAnimationKey, StringComparison.OrdinalIgnoreCase) ||
                    !LastLookAtPrefixFrameByInstance.TryGetValue(id, out int seen) || seen != now ||
                    !LookAtDanBaseByInstance.TryGetValue(id, out Transform? bone) || bone == null)
                    continue;

                int parentId = bone.parent != null ? bone.parent.GetInstanceID() : 0;
                if (!SouM41AxialReferences.TryGetValue(id, out var reference) ||
                    reference.Bone == null || reference.Bone.GetInstanceID() != bone.GetInstanceID() ||
                    reference.ParentId != parentId)
                {
                    reference = new SouM41AxialReferenceState { Bone = bone, ParentId = parentId };
                    SouM41AxialReferences[id] = reference;
                }
                // IKProcAgain may have multiple instances in one frame. Never apply twice.
                if (reference.ProcessedFrame == now) continue;
                reference.ProcessedFrame = now;
                if (!SouM41AxialMath.Normalize(ToNumerics(bone.localRotation), out var native))
                    continue;

                bool enteringMinusOne = loopKnown && reference.HasLoop &&
                    reference.LastLoop != -1 && loopType == -1;
                // Resource exit clears this state. Its first known loop observation therefore
                // also covers entering sou_m_41 directly at -1 while the plugin stays enabled.
                bool resourceEnteredAtMinusOne = loopKnown && !reference.HasLoop && loopType == -1;
                if (loopKnown)
                {
                    if (loopType != -1) reference.Locked = false;
                    reference.HasLoop = true;
                    reference.LastLoop = loopType;
                }

                NQ output = native;
                if (enteringMinusOne || enableAtMinusOne || resourceEnteredAtMinusOne)
                {
                    reference.Locked = true;
                    reference.PreviousOutput = SouM41DefaultAxialReference;
                    LogDetailInfo(LogPrefix + $"[SOU-M41-AXIAL-REFERENCE] instance={id}; lock=started; frame={now}; fixedReference=(0,0,0,1); pluginEnabledNow={enableAtMinusOne}; loopEnteredMinusOne={enteringMinusOne}; resourceEnteredAtMinusOne={resourceEnteredAtMinusOne}.");
                }
                // Keep tracking loop transitions while blocked, but do not write any display
                // rotation or advance PreviousOutput through a D_ clip. Resume the preserved
                // reference when D_ disappears if this -1 session is still active.
                if (reference.Locked && allowAxialCorrection)
                {
                    // Transport last displayed twist to this frame's native forward.
                    // This is a local-Z-only correction, even when X/Y aim changes.
                    if (!SouM41AxialMath.Transport(reference.PreviousOutput, native, out output))
                        continue;
                    reference.PreviousOutput = output;
                }

                if (!SouM41AxialMath.Same(native, output))
                {
                    var written = ToUnity(output);
                    SouM41PostIkAxialRolls[id] = new PostIkAxialRollState
                    {
                        DanBase = bone, NativeLocalRotation = bone.localRotation,
                        WrittenLocalRotation = written
                    };
                    bone.localRotation = written;
                }
            }
        }
        catch (Exception e)
        {
            LogSource.LogWarning(LogPrefix + $"[SOU-M41-AXIAL-ROLL] Post-IK axial correction failed safely: {e.GetType().Name}: {e.Message}");
        }
    }

    static void RestoreSouM41PostIkAxialRoll(int id, string reason)
    {
        if (!SouM41PostIkAxialRolls.TryGetValue(id, out var old)) return;
        try
        {
            // Preserve fresh animation input. Restore only while we still own the value,
            // as in KeepLength; unconditional restoration can resurrect yesterday's aim.
            if (old.DanBase != null &&
                SouM41AxialMath.Same(ToNumerics(old.DanBase.localRotation), ToNumerics(old.WrittenLocalRotation)))
                old.DanBase.localRotation = old.NativeLocalRotation;
        }
        catch (Exception e)
        {
            LogSource.LogWarning(LogPrefix + $"[SOU-M41-AXIAL-ROLL] restore failed; instance={id}; reason={reason}; error={e.GetType().Name}: {e.Message}");
        }
        finally
        {
            SouM41PostIkAxialRolls.Remove(id);
        }
    }

    static void PrepareAxialLengthFrame(object instance, int id, string resourceKey)
    {
        try
        {
            var target = Get<Transform>(instance, "_lookAtNullT");
            var danBase = Get<Transform>(instance, "_danBase");
            var danTop = Get<Transform>(instance, "_danTop");
            if (danBase == null || danTop == null)
            {
                LogDetailWarning(LogPrefix + $"[ANIMATION-LENGTH] Required shaft transform missing for instance={id}; danBase={danBase != null}, danTop={danTop != null}.");
                return;
            }

            // IMPORTANT: do not move the female IK target in Prefix. If IK solves toward
            // an extended target, the resulting extended danTop pose can be mistaken for
            // the next frame's native length, compounding the multiplier exponentially.
            // Instead, let native IK run unchanged, capture its native endpoint in Postfix,
            // and apply the ratio only after the native solve.
            var frame = new FrameState
            {
                Valid = true,
                Prepared = true,
                AxialLengthMode = true,
                TargetName = resourceKey,
                DataName = resourceKey,
                Target = target!,
                DanBase = danBase,
                DanTop = danTop,
                TopRotationBeforeAxial = danTop.localRotation,
                OriginalTargetPosition = target != null ? target.localPosition : Vector3.zero,
                OriginalTargetRotation = target != null ? target.localRotation : Quaternion.identity
            };
            Frames[id] = frame;

            if (!AxialLengthAppliedLogInstances.Contains(id) && detailLogging.Value)
                LogSource.LogInfo(LogPrefix + $"[ANIMATION-LENGTH] PREFIX instance={id}; animation={resourceKey}; waiting for native IK result; target is not modified.");
        }
        catch (Exception e)
        {
            LogSource.LogWarning(LogPrefix + $"[ANIMATION-LENGTH] Prefix failed safely: {e.GetType().Name}: {e.Message}");
        }
    }

    static void LateUpdatePostfix(object __instance)
    {
        int id = ObjectKey(__instance);

        if (!Frames.TryGetValue(id, out var frame) || !frame.Valid) return;
        try
        {
            if (frame.BlacklistNoRollOnly)
            {
                var blacklistDanBase = frame.DanBase;
                if (blacklistDanBase == null) return;

                // Capture the native post-IK rotation before constraining Z. The next Prefix
                // restores this snapshot through RestoreFrameState, matching the normal branch's
                // non-accumulating correction lifecycle.
                frame.BaseRotationBeforeCorrection = blacklistDanBase.localRotation;
                frame.BaseScaleBeforeCorrection = blacklistDanBase.localScale;
                if (frame.DanTop != null)
                {
                    frame.TopRotationBeforeCorrection = frame.DanTop.localRotation;
                    frame.TopScaleBeforeCorrection = frame.DanTop.localScale;
                }
                frame.HasMalePose = true;
                var euler = blacklistDanBase.localEulerAngles;
                blacklistDanBase.localEulerAngles = new Vector3(euler.x, euler.y, 0f);
                Frames[id] = frame;
                LogNoRollStateChange(id, "ANIMATION-BLACKLIST-NOROLL", frame.TargetName,
                    $"animation={frame.TargetName}; localZ=0; penetrationCorrection=False; mouthCorrection=False; nativeRotationRestoredNextFrame=True.");
                return;
            }

            var danBase = frame.DanBase;
            var danTop = frame.DanTop;
            var target = frame.Target;
            // Axial length mode only needs the male shaft transforms. Some animation
            // phases temporarily have no female IK target; that must not suppress the
            // post-IK length correction. The regular correction path still requires target.
            if (!frame.Prepared || danBase == null || danTop == null ||
                (!frame.AxialLengthMode && target == null)) return;

            if (frame.HouM52AbsoluteExtensionMode)
            {
                // Snapshot the native IK endpoint before moving it. Prefix restores this exact
                // local position next frame, preventing the extension from accumulating.
                frame.AxialOriginalTopLocalPosition = danTop.localPosition;
                frame.HasAxialOriginalTopLocalPosition = true;
                // Use the region's existing tip-size control. Capture native scale before
                // applying it so RestoreFrameState restores it next frame.
                frame.AxialOriginalTopLocalScale = danTop.localScale;
                frame.HasAxialOriginalTopLocalScale = true;
                float configuredTipSize = frame.SouM38VaginaExtensionMode ? vaginaSize.Value : mouthSize.Value;
                float tipSizeMultiplier = Mathf.Clamp(configuredTipSize, 0.5f, 2.0f);
                danTop.localScale = new Vector3(tipSizeMultiplier, tipSizeMultiplier, 1f);

                Vector3 axis = danTop.position - danBase.position;
                float nativeLength = axis.magnitude;
                Transform? femaleReference = frame.SouM38VaginaExtensionMode ? frame.FemaleKokan : frame.FemaleHead;
                float nativeLength1 = femaleReference != null
                    ? Vector3.Distance(danBase.position, femaleReference.position)
                    : nativeLength;
                // Keep the native shaft axis direction, but use the larger of the native
                // shaft length and the base-to-female-reference distance as the effective baseline.
                float effectiveNativeLength = nativeLength >= nativeLength1 ? nativeLength : nativeLength1;
                string lengthSource = nativeLength >= nativeLength1 ? "nativeLength" : "nativeLength1";
                float extension = FixedAddedLength;
                if (nativeLength < 0.0001f || axis.sqrMagnitude < 1e-8f)
                {
                    if (frame.SouM38VaginaExtensionMode)
                        StopSouM38FrontClip(id, "native-shaft-axis-invalid");
                    LogDetailWarning(LogPrefix + $"[DYNAMIC-EXTEND] Invalid native shaft axis/length for instance={id}; animation={frame.TargetName}; skipping extension.");
                    Frames[id] = frame;
                    return;
                }
                Vector3 direction = axis / nativeLength;
                Vector3 nativeTopWorld = danTop.position;
                Vector3 nativeBaseWorld;

                // tok_m_30 previously prevented axial shaft roll by removing only the
                // male base bone's local-Z roll. The dynamic-length branch returned before
                // the old axial-mode no-roll block, so LoopType 0/1/2 lost that constraint.
                // Restore the native base rotation before changing it, then apply the same
                // local-Z-only constraint for tok_m_30. RestoreFrameState restores this
                // captured rotation on the next frame/transition, so the edit never accumulates.
                bool tokM30LoopFound = TryGetCurrentLoopType(__instance, id, out int tokM30LoopType, out string tokM30LoopSource);
                bool tokM30NoAxialRoll = frame.TargetName.Equals(MouthLengthAnimationKey, StringComparison.OrdinalIgnoreCase)
                    && tokM30LoopFound && (tokM30LoopType == 1 || tokM30LoopType == 2);
                if (tokM30NoAxialRoll)
                {
                    // The anti-axial-roll constraint is intentionally active only in LoopType 1/2.
                    // LoopType 0 must preserve the game's native danBase rotation without constraint.
                    frame.AxialOriginalBaseLocalRotation = danBase.localRotation;
                    frame.HasAxialOriginalBaseLocalRotation = true;
                    Vector3 tokM30BaseEuler = danBase.localEulerAngles;
                    danBase.localEulerAngles = new Vector3(tokM30BaseEuler.x, tokM30BaseEuler.y, 0f);
                    nativeBaseWorld = danBase.position;
                    LogNoRollStateChange(id, "TOK-M30-NOROLL",
                        $"applied;looptype={tokM30LoopType};source={tokM30LoopSource}",
                        $"looptype={tokM30LoopType}; source={tokM30LoopSource}; applied=True; mode=local-Z-roll-only.");
                }
                else
                {
                    nativeBaseWorld = danBase.position;
                    if (frame.TargetName.Equals(MouthLengthAnimationKey, StringComparison.OrdinalIgnoreCase))
                        LogNoRollStateChange(id, "TOK-M30-NOROLL",
                            $"not-applied;looptype={(tokM30LoopFound ? tokM30LoopType.ToString() : "unavailable")};source={tokM30LoopSource}",
                            $"looptype={(tokM30LoopFound ? tokM30LoopType.ToString() : "unavailable")}; source={tokM30LoopSource}; applied=False; reason=constraint-only-for-looptype-1-or-2.");
                }

                danTop.position = nativeBaseWorld + direction * (effectiveNativeLength + extension);
                float measuredLength = Vector3.Distance(danBase.position, danTop.position);
                if (frame.SouM38VaginaExtensionMode)
                    ApplySouM38FrontClip(__instance, id, danBase, danTop, nativeTopWorld, direction);
                if (detailLogging.Value) LogSource.LogInfo(LogPrefix + $"[DYNAMIC-EXTEND] instance={id}; animation={frame.TargetName}; base={danBase.name}; top={danTop.name}; nativeLength={nativeLength:F5}; nativeLength1={nativeLength1:F5}; effectiveNativeLength={effectiveNativeLength:F5}; lengthSource={lengthSource}; addedLength={extension:F5}; finalLength={measuredLength:F5}; tipSize={tipSizeMultiplier:F3}; baseWorld={nativeBaseWorld}; nativeTopWorld={nativeTopWorld}; femaleReferenceBone={(femaleReference != null ? femaleReference.name : "<unavailable>")}; femaleReferenceWorld={(femaleReference != null ? femaleReference.position.ToString() : "<unavailable>")}; finalTopWorld={danTop.position}; baseTransformUnchanged=True; mode={(frame.SouM38VaginaExtensionMode ? "sou_m_38-after-native-IK-vaginal-dynamic-baseline-additive" : "after-native-LateUpdate-dynamic-baseline-additive")}.");
                Frames[id] = frame;
                return;
            }

            if (frame.AxialLengthMode)
            {
                // Save the unmodified native IK endpoint BEFORE applying our ratio. The
                // Prefix restores this value next frame, so the multiplier is always based
                // on the game's current native pose and can never compound frame-to-frame.
                frame.AxialOriginalTopLocalPosition = danTop.localPosition;
                frame.HasAxialOriginalTopLocalPosition = true;
                frame.AxialOriginalBaseLocalRotation = danBase.localRotation;
                frame.HasAxialOriginalBaseLocalRotation = true;

                Vector3 axis = danTop.position - danBase.position;
                float nativeLength = axis.magnitude;
                if (nativeLength < 0.001f)
                {
                    axis = danBase.forward;
                    nativeLength = Vector3.Distance(danBase.position, danTop.position);
                }
                if (axis.sqrMagnitude < 1e-8f || nativeLength < 0.001f)
                {
                    LogDetailWarning(LogPrefix + $"[ANIMATION-LENGTH] Native shaft axis/length invalid for instance={id}; skipping ratio this frame.");
                    Frames[id] = frame;
                    return;
                }

                frame.AxialDirectionWorld = axis.normalized;
                bool mouthLengthAnimation = frame.TargetName.Equals(MouthLengthAnimationKey, StringComparison.OrdinalIgnoreCase);
                if (mouthLengthAnimation)
                {
                    // Capture native top rotation for restoration on the next frame.
                    frame.AxialOriginalTopLocalRotation = danTop.localRotation;
                    frame.HasAxialOriginalTopLocalRotation = true;
                }
                const float multiplier = 1.24f; // Former default; retained only as an internal fallback.
                // tok_m_30 LoopType 0/1/2 is handled by the dynamic-baseline branch above.
                float absoluteExtension = 0f;
                frame.AxialTargetLength = nativeLength * multiplier + absoluteExtension;

                // The animation-specific axial mode previously returned before the normal
                // region correction path could apply its Penis Size slider. Apply the same
                // danTop scale convention here, and capture the native scale so the next
                // Prefix/transition cleanup restores it without accumulation.
                frame.AxialOriginalTopLocalScale = danTop.localScale;
                frame.HasAxialOriginalTopLocalScale = true;
                float tipSizeMultiplier = mouthLengthAnimation ? mouthSize.Value : vaginaSize.Value;
                danTop.localScale = new Vector3(tipSizeMultiplier, tipSizeMultiplier, 1f);

                // For フェラオナニー, use the same proven local-Z roll removal used by
                // the regular correction path. The prior danTop.LookRotation attempt changed
                // the tip orientation only and did not remove the roll seen on the shaft root.
                // Preserve the native X/Y Euler angles; zero only danBase's local Z roll.
                bool mouthLoopFound = TryGetCurrentLoopType(__instance, id, out int mouthLoopType, out string mouthLoopSource);
                bool applyMouthNoRoll = mouthLengthAnimation && mouthLoopFound && (mouthLoopType == 1 || mouthLoopType == 2);
                if (applyMouthNoRoll)
                {
                    var mouthBaseEuler = danBase.localEulerAngles;
                    danBase.localEulerAngles = new Vector3(mouthBaseEuler.x, mouthBaseEuler.y, 0f);
                    LogNoRollStateChange(id, "MOUTH-NOROLL",
                        $"applied;looptype={mouthLoopType};source={mouthLoopSource}",
                        $"looptype={mouthLoopType}; source={mouthLoopSource}; applied=True; mode=local-Z-roll-only.");
                }
                else if (mouthLengthAnimation)
                {
                    LogNoRollStateChange(id, "MOUTH-NOROLL",
                        $"not-applied;looptype={(mouthLoopFound ? mouthLoopType.ToString() : "unavailable")};source={mouthLoopSource}",
                        $"looptype={(mouthLoopFound ? mouthLoopType.ToString() : "unavailable")}; source={mouthLoopSource}; applied=False; reason=constraint-only-for-looptype-1-or-2.");
                }

                // danTop is placed after root roll removal so its final world position remains
                // exactly on the native shaft axis, extended by the requested length.
                Vector3 constrainedEndpoint = danBase.position + frame.AxialDirectionWorld * frame.AxialTargetLength;
                danTop.position = constrainedEndpoint;

                float measured = Vector3.Distance(danBase.position, danTop.position);
                if (AxialLengthAppliedLogInstances.Add(id))
                    LogDetailInfo(LogPrefix + $"[ANIMATION-LENGTH] APPLIED instance={id}; animation={frame.TargetName}; nativeLength={nativeLength:F4}; multiplier={multiplier:F3}; absoluteExtension={absoluteExtension:F3}; tipSize={tipSizeMultiplier:F3}; targetLength={frame.AxialTargetLength:F4}; measuredLength={measured:F4}; native IK target untouched; no-roll mouth root-local-Z={(applyMouthNoRoll ? "zeroed" : "unchanged")}.");
                else if (detailLogging.Value)
                    LogSource.LogInfo(LogPrefix + $"[ANIMATION-LENGTH] FRAME instance={id}; animation={frame.TargetName}; nativeLength={nativeLength:F4}; multiplier={multiplier:F3}; absoluteExtension={absoluteExtension:F3}; tipSize={tipSizeMultiplier:F3}; targetLength={frame.AxialTargetLength:F4}; measuredLength={measured:F4}; axis={frame.AxialDirectionWorld}.");
                Frames[id] = frame;
                return;
            }

            // Capture Aicomi's unmodified pose. The next prefix restores this pose before
            // Aicomi evaluates the next frame, so our rotation and scale never accumulate.
            frame.BaseRotationBeforeCorrection = danBase.localRotation;
            frame.TopRotationBeforeCorrection = danTop.localRotation;
            frame.BaseScaleBeforeCorrection = danBase.localScale;
            frame.TopScaleBeforeCorrection = danTop.localScale;
            frame.HasMalePose = true;

            var female = frame.Female;
            if (frame.TargetName == "k_f_kokan_00")
            {
                bool isLegacyVagina = AnimationResourceByInstance.TryGetValue(id, out string? vaginalResource) &&
                    vaginalResource.Equals("sou_m_33", StringComparison.OrdinalIgnoreCase);
                if (vaginaBending.Value)
                {
                    Vector3 dir = target.InverseTransformDirection(danBase.forward).normalized;
                    float angle = Mathf.Atan2(dir.z, dir.y) * Mathf.Rad2Deg;
                    float bendingBaseline = isLegacyVagina ? 26f : 8.5f;
                    bool isSouM24Bending = AnimationResourceByInstance.TryGetValue(id, out string? bendingResource) &&
                        bendingResource.Equals("sou_m_24", StringComparison.OrdinalIgnoreCase);
                    float effectiveBendingLimit = isSouM24Bending
                        ? vaginaBendingLimit.Value * 0.5f
                        : vaginaBendingLimit.Value;
                    angle = -Mathf.Clamp(frame.CharacterOrientation * angle - bendingBaseline * frame.PenisOrientation,
                        -effectiveBendingLimit, effectiveBendingLimit);
                    danTop.localRotation *= Quaternion.Euler(angle * frame.PenetrationRate, 0f, 0f);
                }
                // Legacy vaginal animations use the original Kokan01 reference; all vaginal
                // animations retain EntryWorld as a safe fallback when the helper is unavailable.
                Vector3 vaginaReferenceWorld = female.Kokan01 != null
                    ? female.Kokan01.position
                    : frame.EntryWorld;
                ApplyBaseY(danBase, vaginaReferenceWorld, frame.CharacterOrientation);

#if false // LEGACY ONLY: sou_m_04 previous Postfix bending/reference behavior; intentionally disabled in previous implementation.
                bool isSouM04 = AnimationResourceByInstance.TryGetValue(id, out string? legacyVaginalResource) &&
                    legacyVaginalResource.Equals("sou_m_04", StringComparison.OrdinalIgnoreCase);
                if (vaginaBending.Value)
                {
                    Vector3 dir = target.InverseTransformDirection(danBase.forward).normalized;
                    float angle = Mathf.Atan2(dir.z, dir.y) * Mathf.Rad2Deg;
                    float bendingBaseline = isSouM04 ? 26f : 8.5f;
                    angle = -Mathf.Clamp(frame.CharacterOrientation * angle - bendingBaseline * frame.PenisOrientation, -20f, 20f);
                    danTop.localRotation *= Quaternion.Euler(angle * frame.PenetrationRate, 0f, 0f);
                }
                if (isSouM04 && female.Kokan01 != null)
                    ApplyBaseY(danBase, female.Kokan01.position, frame.CharacterOrientation);
                else
                    ApplyBaseY(danBase, frame.EntryWorld, frame.CharacterOrientation);
#endif
                danTop.localScale = new Vector3(vaginaSize.Value, vaginaSize.Value, 1f);
            }
            else if (frame.TargetName == "k_f_ana_00")
            {
                if (analBending.Value)
                {
                    Vector3 dir = target.InverseTransformDirection(danBase.forward).normalized;
                    float angle = Mathf.Atan2(dir.z, dir.y) * Mathf.Rad2Deg;
                    float bendingLimit = analBendingLimit.Value;
                    angle = -Mathf.Clamp(frame.CharacterOrientation * angle - 8.5f * frame.PenisOrientation,
                        -bendingLimit, bendingLimit);
                    danTop.localRotation *= Quaternion.Euler(angle * frame.PenetrationRate, 0f, 0f);
                }
                ApplyBaseY(danBase, frame.EntryWorld, frame.CharacterOrientation);
                danTop.localScale = new Vector3(analSize.Value, analSize.Value, 1f);
            }
            else if (frame.TargetName == "k_f_head_00")
            {
                if (mouthBending.Value)
                {
                    // Preserve the raw-dot -> QuantizedDot -> correction calculation.
                    float rawDot = Vector3.Dot(target.up,
                        danBase.parent != null ? danBase.parent.up : danBase.up);
                    float dot = QuantizedDot(rawDot, 0.3f);
                    Vector3 dir = target.InverseTransformDirection(danBase.forward).normalized;
                    float angle = Mathf.Atan2(dir.y, dir.z) * Mathf.Rad2Deg;
                    float corrected = angle >= 0f ? 180f - angle : -180f - angle;
                    float bendingLimit = mouthBendingLimit.Value;
                    float bendFactor = Mathf.Clamp(corrected - 7f, -bendingLimit, bendingLimit);
                    float correction = dot * bendFactor * frame.PenetrationRate;
                    danTop.localRotation *= Quaternion.Euler(correction, 0f, 0f);
                }
                if (female.Head03 != null)
                {
                    Vector3 dirWorld = female.Head03.position - danBase.position;
                    Vector3 local = danBase.InverseTransformDirection(dirWorld);
                    float yAngle = Mathf.Atan2(local.x, local.z) * Mathf.Rad2Deg;
                    var e = danBase.localEulerAngles;
                    danBase.localEulerAngles = new Vector3(e.x, e.y + yAngle, e.z);
                }
                danTop.localScale = new Vector3(mouthSize.Value, mouthSize.Value, 1f);
            }

            // sou_m_57 isolation test: this animation behaves normally without the plugin,
            // but shows unexpected axial roll with the standard local-Z zeroing constraint.
            // Skip only this final anti-roll constraint for sou_m_57; all region corrections
            // and all other animations retain their existing behavior.
            bool skipSouM57NoRoll = AnimationResourceByInstance.TryGetValue(id, out string? activeResourceForRoll)
                && activeResourceForRoll.Equals(SouM57NoRollIsolationAnimationKey, StringComparison.OrdinalIgnoreCase);
            if (skipSouM57NoRoll)
            {
                LogNoRollStateChange(id, "SOUM57-NOROLL",
                    "skip-standard-local-Z-zeroing",
                    $"animation={activeResourceForRoll}; skippedStandardLocalZZeroing=True.");
            }
            else
            {
                LogNoRollStateChange(id, "SOUM57-NOROLL", "standard-local-Z-zeroing",
                    "standard local-Z zeroing active.");
                var baseEuler = danBase.localEulerAngles;
                danBase.localEulerAngles = new Vector3(baseEuler.x, baseEuler.y, 0f);
            }
            Frames[id] = frame;
        }
        catch (Exception e)
        {
            LogSource.LogWarning(LogPrefix + $" Postfix correction failed safely: {e.GetType().Name}: {e.Message}");
        }
        finally
        {
            // Restore temporary IK target/helper changes immediately after the game has
            // consumed them. Only the corrected male pose remains until next frame.
            try
            {
                if (!frame.AxialLengthMode && frame.Target != null)
                {
                    frame.Target.localPosition = frame.OriginalTargetPosition;
                    frame.Target.localRotation = frame.OriginalTargetRotation;
                }
                if (frame.Helper != null)
                {
                    frame.Helper.localPosition = frame.HelperOriginalPosition;
                    frame.Helper.localRotation = frame.HelperOriginalRotation;
                }
            }
            catch { }
        }
    }

    static void RestorePreviousMalePose(object instance, int id)
    {
        if (!Frames.TryGetValue(id, out var old)) return;
        RestoreFrameState(old, id, "next-frame");
    }

    static void RestoreFrameState(FrameState old, int id, string reason)
    {
        try
        {
            // Restore temporary target/helper edits too, in case a transition interrupted the
            // usual postfix finally block. Axial mode never edits the native IK target.
            if (!old.AxialLengthMode && old.Target != null)
            {
                old.Target.localPosition = old.OriginalTargetPosition;
                old.Target.localRotation = old.OriginalTargetRotation;
            }
            if (old.Helper != null)
            {
                old.Helper.localPosition = old.HelperOriginalPosition;
                old.Helper.localRotation = old.HelperOriginalRotation;
            }

            if (old.AxialLengthMode)
            {
                if (old.DanBase != null && old.HasAxialOriginalBaseLocalRotation)
                    old.DanBase.localRotation = old.AxialOriginalBaseLocalRotation;
                if (old.DanTop != null)
                {
                    if (old.HasAxialOriginalTopLocalPosition)
                        old.DanTop.localPosition = old.AxialOriginalTopLocalPosition;
                    if (old.HasAxialOriginalTopLocalRotation)
                        old.DanTop.localRotation = old.AxialOriginalTopLocalRotation;
                    if (old.HasAxialOriginalTopLocalScale)
                        old.DanTop.localScale = old.AxialOriginalTopLocalScale;
                }
            }

            if (old.HasMalePose)
            {
                if (old.DanBase != null)
                {
                    old.DanBase.localRotation = old.BaseRotationBeforeCorrection;
                    old.DanBase.localScale = old.BaseScaleBeforeCorrection;
                }
                if (old.DanTop != null)
                {
                    old.DanTop.localRotation = old.TopRotationBeforeCorrection;
                    old.DanTop.localScale = old.TopScaleBeforeCorrection;
                }
            }
        }
        catch (Exception e)
        {
            LogSource.LogWarning(LogPrefix + $"[RESTORE] instance={id}; reason={reason}; failed={e.GetType().Name}: {e.Message}");
        }
    }

    static void RestoreAndClearRuntimeState(string reason, bool clearSceneReference)
    {
        foreach (var pair in new List<KeyValuePair<int, FrameState>>(Frames))
            RestoreFrameState(pair.Value, pair.Key, reason);
        foreach (int id in new List<int>(SouM41PostIkAxialRolls.Keys))
            RestoreSouM41PostIkAxialRoll(id, reason);
        foreach (int id in new List<int>(SouM38FrontClips.Keys))
            StopSouM38FrontClip(id, "runtime-state-clear:" + reason);

        Frames.Clear();
        BoneCache.Clear();
        LookAtDanBaseByInstance.Clear();
        SouM41PostIkAxialRolls.Clear();
        LastLookAtPrefixFrameByInstance.Clear();
        NativeSettleRequiredLookAtInstances.Clear();
        SouM41AxialReferences.Clear();
        SouM38FrontClips.Clear();
        AnimationByInstance.Clear();
        AnimationResourceByInstance.Clear();
        AnimationMetadataByInstance.Clear();
        LastAxialLoopGateState.Clear();
        LastAxialLoopTypeByInstance.Clear();
        LastObservedAnimationResourceByInstance.Clear();
        AxialLengthAppliedLogInstances.Clear();
        LastNoRollLogState.Clear();
        LastSetDataStrings.Clear();
        LastAnimationDiagnosticSignature.Clear();
        if (clearSceneReference) CurrentHScene = null;
        LogDetailInfo(LogPrefix + $"[RESTORE] boundary={reason}; restoredFramesAndClearedState=True.");
    }

    static void ApplyBaseY(Transform danBase, Vector3 entryWorld, float orientation)
    {
        Vector3 local = danBase.InverseTransformDirection(entryWorld - danBase.position);
        float weight = Mathf.InverseLerp(0.01f, 0.05f, Mathf.Abs(local.z));
        Vector2 planar = new Vector2(local.x, local.z);
        if (weight > 0f && planar.sqrMagnitude < 1e-6f) return;
        float y = Mathf.Atan2(local.x, local.z) * Mathf.Rad2Deg * weight * orientation;
        if (float.IsNaN(y) || float.IsInfinity(y)) return;
        var e = danBase.localEulerAngles;
        danBase.localEulerAngles = new Vector3(e.x, e.y + Mathf.DeltaAngle(0f, y), e.z);
    }

    static string ClassifyTarget(string rawName)
    {
        // Only deterministic mappings are allowed in this clean port.
        // k_f_kosi02_01 is context-dependent in 3P data and must not be guessed.
        return rawName switch
        {
            "k_f_kokan_00" => "k_f_kokan_00",
            "k_f_kosi02_00" => "k_f_kokan_00",
            "k_f_ana_00" => "k_f_ana_00",
            "k_f_kosi02_03" => "k_f_ana_00",
            "k_f_head_00" => "k_f_head_00",
            "k_f_kosi02_01" => "ambiguous",
            _ => ""
        };
    }

    static void LogNoRollStateChange(int instanceId, string category, string state, string details)
    {
        if (!detailLogging.Value) return;
        string key = instanceId.ToString() + ":" + category;
        if (LastNoRollLogState.TryGetValue(key, out string? previous) && previous == state) return;
        LastNoRollLogState[key] = state;
        LogSource.LogInfo(LogPrefix + $"[{category}] instance={instanceId}; {details}");
    }

    static float QuantizedDot(float dot, float threshold = 0.7f)
    {
        if (dot < -threshold) return -1f;
        if (dot > threshold) return 1f;
        return 0f;
    }

    static FemaleBones GetFemaleBones(Transform target, string targetName)
    {
        int key = target.GetInstanceID();
        if (BoneCache.TryGetValue(key, out var cached)) return cached;
        var bones = new FemaleBones();
        Transform? root = target;
        for (int i = 0; i < 18 && root != null; i++)
        {
            bones.CfJKokan ??= FindDeep(root, "cf_j_kokan");
            bones.CfSAnal ??= FindDeep(root, "cf_s_ana");
            bones.Kokan01 ??= FindDeep(root, "k_f_kokan_01");
            bones.Ana01 ??= FindDeep(root, "k_f_ana_01");
            bones.Head03 ??= FindDeep(root, "k_f_head_03");
            if ((targetName == "k_f_kokan_00" && bones.Kokan01 != null) ||
                (targetName == "k_f_ana_00" && bones.Ana01 != null) ||
                (targetName == "k_f_head_00" && bones.Head03 != null)) break;
            root = root.parent;
        }
        BoneCache[key] = bones;
        if (detailLogging.Value)
            LogSource.LogInfo(LogPrefix + $" Bones target={targetName}: kokan={bones.CfJKokan?.name}, anal={bones.CfSAnal?.name}, kokan01={bones.Kokan01?.name}, ana01={bones.Ana01?.name}, head03={bones.Head03?.name}.");
        return bones;
    }

    static Transform? FindDeep(Transform root, string name)
    {
        if (root.name == name) return root;
        for (int i = 0; i < root.childCount; i++)
        {
            var found = FindDeep(root.GetChild(i), name);
            if (found != null) return found;
        }
        return null;
    }

    static void HSceneDisposePostfix()
    {
        RestoreAndClearRuntimeState("HScene.Dispose", true);
    }

    static Type? FindType(string fullName)
    {
        foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            try
            {
                var type = asm.GetType(fullName, false);
                if (type != null) return type;
            }
            catch { }
        }
        return null;
    }

    static MethodInfo? FindMethod(Type type, string name, int parameterCount)
    {
        foreach (var method in type.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            if (method.Name == name && method.GetParameters().Length == parameterCount)
                return method;
        return null;
    }

    static object? Get(object obj, string name)
    {
        try
        {
            var type = obj.GetType();
            var property = type.GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (property != null) return property.GetValue(obj);
            var field = type.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (field != null) return field.GetValue(obj);
        }
        catch { }
        return null;
    }

    static T? Get<T>(object obj, string name) where T : class => Get(obj, name) as T;

    static int ObjectKey(object obj)
    {
        try
        {
            var method = obj.GetType().GetMethod("GetInstanceID", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (method != null && method.ReturnType == typeof(int))
                return (int)method.Invoke(obj, null)!;
        }
        catch { }
        return obj.GetHashCode();
    }

    sealed class FemaleBones
    {
        public Transform? CfJKokan;
        public Transform? CfSAnal;
        public Transform? Kokan01;
        public Transform? Ana01;
        public Transform? Head03;
    }

    sealed class PostIkAxialRollState
    {
        public Transform DanBase = null!;
        public Quaternion NativeLocalRotation;
        public Quaternion WrittenLocalRotation;
    }

    sealed class SouM41AxialReferenceState
    {
        public Transform Bone = null!;
        public int ParentId;
        public bool HasLoop, Locked;
        public int LastLoop;
        public int ProcessedFrame = -1;
        public NQ PreviousOutput;
    }

    sealed class FrameState
    {
        public bool Valid;
        public bool Prepared;
        public bool AxialLengthMode;
        public bool HouM52AbsoluteExtensionMode;
        public bool SouM38VaginaExtensionMode;
        public bool BlacklistNoRollOnly;
        public Vector3 AxialDirectionWorld;
        public float AxialTargetLength;
        public Vector3 AxialOriginalTopLocalPosition;
        public bool HasAxialOriginalTopLocalPosition;
        public Quaternion AxialOriginalBaseLocalRotation;
        public bool HasAxialOriginalBaseLocalRotation;
        public Quaternion TopRotationBeforeAxial;
        public Quaternion AxialOriginalTopLocalRotation;
        public bool HasAxialOriginalTopLocalRotation;
        public Vector3 AxialOriginalTopLocalScale;
        public bool HasAxialOriginalTopLocalScale;
        public string TargetName = "";
        public string DataName = "";
        public Transform Target = null!;
        public Transform DanBase = null!;
        public Transform DanTop = null!;
        public Transform? FemaleHead;
        public Transform? FemaleKokan;
        public FemaleBones Female = null!;
        public Transform? Helper;
        public Vector3 OriginalTargetPosition;
        public Quaternion OriginalTargetRotation;
        public Vector3 HelperOriginalPosition;
        public Quaternion HelperOriginalRotation;
        public Vector3 EntryWorld;
        public float CharacterOrientation;
        public float PenisOrientation;
        public float PenetrationRate;
        public float MouthFaceDepth;
        public bool HasMalePose;
        public Quaternion BaseRotationBeforeCorrection;
        public Quaternion TopRotationBeforeCorrection;
        public Vector3 BaseScaleBeforeCorrection;
        public Vector3 TopScaleBeforeCorrection;
    }
}

// Axial transport adapted from AC_KeepLength RollPolicy (MIT, lelin133; see THIRD_PARTY_NOTICES).
// Pure managed math makes the forward-preservation invariant testable without Unity.
internal static class SouM41AxialMath
{
    internal static bool Normalize(NQ q, out NQ result)
    {
        result = NQ.Identity;
        float n = q.LengthSquared();
        if (!float.IsFinite(n) || n < 1e-12f) return false;
        result = NQ.Normalize(q);
        return true;
    }

    internal static bool Same(NQ a, NQ b) => Normalize(a, out a) && Normalize(b, out b) &&
        MathF.Abs(NQ.Dot(a, b)) >= 0.999999f;

    static bool Align(NQ reference, NQ native, out NQ output)
    {
        output = native;
        if (!Normalize(reference, out reference) || !Normalize(native, out native)) return false;
        NQ delta = NQ.Conjugate(reference) * native;
        float n = delta.Z * delta.Z + delta.W * delta.W;
        if (n < 1e-8f) return false;
        float scale = 1f / MathF.Sqrt(n);
        NQ twist = new NQ(0f, 0f, delta.Z * scale, delta.W * scale);
        output = NQ.Normalize(native * NQ.Conjugate(twist));
        return true;
    }

    internal static bool Transport(NQ reference, NQ native, out NQ output)
    {
        if (Align(reference, native, out output)) return true;
        if (!Normalize(reference, out reference) || !Normalize(native, out native)) return false;
        // Opposite forward axes have no unique shortest swing. Preserve reference up to
        // choose a deterministic half swing, using the same fallback as KeepLength.
        return Align(NQ.Normalize(reference * new NQ(0f, 1f, 0f, 0f)), native, out output);
    }
}

// A temporary, per-frame replacement for the rendered penis mesh.  The original renderer and
// its shared mesh are never modified; the proxy is disposed as soon as sou_m_38 stops using it.
internal sealed class SouM38FrontClipDisplay : IDisposable
{
    readonly SkinnedMeshRenderer source;
    readonly Mesh sourceMesh;
    readonly Mesh baked = null!;
    readonly Mesh output = null!;
    readonly GameObject proxy = null!;
    readonly MeshRenderer renderer = null!;
    readonly MaterialPropertyBlock properties = null!;
    readonly int ownerId, topBoneId, baseBoneId;
    readonly bool previousForceOff;
    public int Frame { get; private set; }
    public int TriangleCount { get; private set; }

    // Deliberately follows AC_KeepLength's renderer discovery path: enumerate below the
    // male Human's GameObject, rather than below a shaft-bone transform.
    public static SouM38FrontClipDisplay? Find(GameObject humanRoot, Transform top, Transform basis)
    {
        SouM38FrontClipDisplay? result = null;
        foreach (SkinnedMeshRenderer candidate in humanRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            if (candidate == null || !candidate.enabled || !candidate.gameObject.activeInHierarchy ||
                candidate.forceRenderingOff || candidate.name != "o_dankon" || candidate.sharedMesh == null)
                continue;

            bool hasTop = false;
            bool hasBase = false;
            foreach (Transform bone in candidate.bones)
            {
                if (bone == null) continue;
                if (bone.GetInstanceID() == top.GetInstanceID()) hasTop = true;
                if (bone.GetInstanceID() == basis.GetInstanceID()) hasBase = true;
            }
            if (!hasTop || !hasBase) continue;

            // Do not guess when a custom body has multiple equally valid penis renderers.
            if (result != null) return null;
            result = new SouM38FrontClipDisplay(candidate, humanRoot.GetInstanceID(), top.GetInstanceID(), basis.GetInstanceID());
        }
        return result;
    }

    SouM38FrontClipDisplay(SkinnedMeshRenderer source, int ownerId, int topBoneId, int baseBoneId)
    {
        this.source = source;
        sourceMesh = source.sharedMesh;
        this.ownerId = ownerId;
        this.topBoneId = topBoneId;
        this.baseBoneId = baseBoneId;
        previousForceOff = source.forceRenderingOff;
        try
        {
            baked = new Mesh { name = "AC_SouM38_Baked" };
            output = new Mesh { name = "AC_SouM38_FrontClipped" };
            output.MarkDynamic();
            proxy = new GameObject("AC_SouM38_FrontClipDisplay");
            proxy.transform.SetParent(source.transform, false);
            proxy.AddComponent<MeshFilter>().sharedMesh = output;
            renderer = proxy.AddComponent<MeshRenderer>();
            renderer.enabled = false;
            properties = new MaterialPropertyBlock();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public bool Valid => source != null && source.sharedMesh != null &&
        source.sharedMesh.GetInstanceID() == sourceMesh.GetInstanceID() && source.enabled &&
        source.gameObject.activeInHierarchy && proxy != null;

    public bool Matches(GameObject humanRoot, Transform top, Transform basis) => Valid &&
        humanRoot.GetInstanceID() == ownerId && top.GetInstanceID() == topBoneId && basis.GetInstanceID() == baseBoneId;

    // Keep the negative side of the plane.  For the penis local-Z axis, that is everything
    // from the base through the native tip; all extended front geometry is omitted.
    public void Apply(Vector3 planePoint, Vector3 worldNormal)
    {
        if (!Valid) throw new InvalidOperationException("sou_m_38 clip source changed");
        if (worldNormal.sqrMagnitude < 1e-8f) throw new InvalidOperationException("sou_m_38 clip normal is zero");

        source.BakeMesh(baked, false);
        Matrix4x4 matrix = source.transform.localToWorldMatrix;
        Vector3 localNormal = matrix.transpose.MultiplyVector(worldNormal);
        float distance = Vector3.Dot(worldNormal, source.transform.position - planePoint);
        SouM38ClipMesh clipped = SouM38PlaneClip.Cut(Read(baked), new N3(localNormal.x, localNormal.y, localNormal.z), distance);
        Write(output, clipped);

        proxy.layer = source.gameObject.layer;
        renderer.sharedMaterials = source.sharedMaterials;
        renderer.shadowCastingMode = source.shadowCastingMode;
        renderer.receiveShadows = source.receiveShadows;
        renderer.lightProbeUsage = source.lightProbeUsage;
        renderer.reflectionProbeUsage = source.reflectionProbeUsage;
        renderer.probeAnchor = source.probeAnchor;
        renderer.renderingLayerMask = source.renderingLayerMask;
        source.GetPropertyBlock(properties);
        renderer.SetPropertyBlock(properties);
        for (int sub = 0; sub < source.sharedMaterials.Length; sub++)
        {
            properties.Clear();
            source.GetPropertyBlock(properties, sub);
            renderer.SetPropertyBlock(properties, sub);
        }

        // Only hide the original after a complete replacement mesh has been produced.
        renderer.enabled = true;
        source.forceRenderingOff = true;
        Frame = Time.frameCount;
        TriangleCount = 0;
        foreach (int[] triangles in clipped.Submeshes) TriangleCount += triangles.Length / 3;
    }

    static SouM38ClipMesh Read(Mesh mesh)
    {
        var uv = new N4[8][];
        // Matches AC_KeepLength and the active Aicomi interop: retain all four UV values.
        var list = new Il2CppSystem.Collections.Generic.List<Vector4>();
        for (int channel = 0; channel < 8; channel++)
        {
            list.Clear();
            mesh.GetUVs(channel, list);
            uv[channel] = new N4[list.Count];
            for (int i = 0; i < list.Count; i++)
            {
                Vector4 value = list[i];
                uv[channel][i] = new N4(value.x, value.y, value.z, value.w);
            }
        }

        Vector3[] vertices = mesh.vertices;
        Vector3[] normals = mesh.normals;
        Vector4[] tangents = mesh.tangents;
        Color[] colors = mesh.colors;
        int[][] submeshes = new int[mesh.subMeshCount][];
        for (int sub = 0; sub < submeshes.Length; sub++) submeshes[sub] = mesh.GetTriangles(sub);

        var positions = new N3[vertices.Length];
        var normalData = new N3[normals.Length];
        var tangentData = new N4[tangents.Length];
        var colorData = new N4[colors.Length];
        for (int i = 0; i < vertices.Length; i++) positions[i] = new N3(vertices[i].x, vertices[i].y, vertices[i].z);
        for (int i = 0; i < normals.Length; i++) normalData[i] = new N3(normals[i].x, normals[i].y, normals[i].z);
        for (int i = 0; i < tangents.Length; i++) tangentData[i] = new N4(tangents[i].x, tangents[i].y, tangents[i].z, tangents[i].w);
        for (int i = 0; i < colors.Length; i++) colorData[i] = new N4(colors[i].r, colors[i].g, colors[i].b, colors[i].a);
        return new SouM38ClipMesh { Positions = positions, Normals = normalData, Tangents = tangentData, Colors = colorData, UV = uv, Submeshes = submeshes };
    }

    static void Write(Mesh mesh, SouM38ClipMesh data)
    {
        mesh.Clear();
        mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
        var positions = new Vector3[data.Positions.Length];
        for (int i = 0; i < positions.Length; i++) positions[i] = new Vector3(data.Positions[i].X, data.Positions[i].Y, data.Positions[i].Z);
        mesh.vertices = positions;
        if (data.Normals.Length != 0)
        {
            var normals = new Vector3[data.Normals.Length];
            for (int i = 0; i < normals.Length; i++) normals[i] = new Vector3(data.Normals[i].X, data.Normals[i].Y, data.Normals[i].Z);
            mesh.normals = normals;
        }
        if (data.Tangents.Length != 0)
        {
            var tangents = new Vector4[data.Tangents.Length];
            for (int i = 0; i < tangents.Length; i++) tangents[i] = new Vector4(data.Tangents[i].X, data.Tangents[i].Y, data.Tangents[i].Z, data.Tangents[i].W);
            mesh.tangents = tangents;
        }
        if (data.Colors.Length != 0)
        {
            var colors = new Color[data.Colors.Length];
            for (int i = 0; i < colors.Length; i++) colors[i] = new Color(data.Colors[i].X, data.Colors[i].Y, data.Colors[i].Z, data.Colors[i].W);
            mesh.colors = colors;
        }
        for (int channel = 0; channel < data.UV.Length; channel++)
        {
            if (data.UV[channel].Length == 0) continue;
            var values = new List<Vector4>(data.UV[channel].Length);
            foreach (N4 value in data.UV[channel]) values.Add(new Vector4(value.X, value.Y, value.Z, value.W));
            mesh.SetUVs(channel, values.ToArray());
        }
        mesh.subMeshCount = data.Submeshes.Length;
        for (int sub = 0; sub < data.Submeshes.Length; sub++) mesh.SetTriangles(data.Submeshes[sub], sub, false);
        mesh.RecalculateBounds();
    }

    public void Dispose()
    {
        if (source != null && source.forceRenderingOff) source.forceRenderingOff = previousForceOff;
        if (renderer != null) renderer.enabled = false;
        if (proxy != null) UObj.Destroy(proxy);
        if (baked != null) UObj.Destroy(baked);
        if (output != null) UObj.Destroy(output);
    }
}

internal sealed class SouM38ClipMesh
{
    public N3[] Positions = Array.Empty<N3>(), Normals = Array.Empty<N3>();
    public N4[] Tangents = Array.Empty<N4>(), Colors = Array.Empty<N4>();
    public N4[][] UV = Array.Empty<N4[]>();
    public int[][] Submeshes = Array.Empty<int[]>();
}

internal static class SouM38PlaneClip
{
    public static SouM38ClipMesh Cut(SouM38ClipMesh input, N3 normal, float distance)
    {
        int count = input.Positions.Length;
        if (!Finite(normal) || !float.IsFinite(distance) || normal.LengthSquared() < 1e-16f)
            throw new ArgumentException("Invalid clipping plane");

        var positions = new List<N3>(input.Positions);
        var normals = Stream(input.Normals, count);
        var tangents = Stream(input.Tangents, count);
        var colors = Stream(input.Colors, count);
        var uv = new List<N4>[input.UV.Length];
        for (int i = 0; i < uv.Length; i++) uv[i] = Stream(input.UV[i], count);
        var signed = new float[count];
        for (int i = 0; i < count; i++)
        {
            if (!Finite(input.Positions[i])) throw new ArgumentException("Non-finite vertex");
            signed[i] = N3.Dot(normal, input.Positions[i]) + distance;
            if (!float.IsFinite(signed[i])) throw new ArgumentException("Non-finite projection");
        }

        var edges = new Dictionary<long, int>();
        int Intersection(int a, int b)
        {
            if (signed[a] == 0) return a;
            if (signed[b] == 0) return b;
            long key = ((long)Math.Min(a, b) << 32) | (uint)Math.Max(a, b);
            if (edges.TryGetValue(key, out int existing)) return existing;
            float t = Math.Clamp(signed[a] / (signed[a] - signed[b]), 0, 1);
            int index = positions.Count;
            positions.Add(N3.Lerp(input.Positions[a], input.Positions[b], t));
            if (normals.Count != 0)
            {
                N3 value = N3.Lerp(input.Normals[a], input.Normals[b], t);
                normals.Add(value.LengthSquared() > 1e-16f ? N3.Normalize(value) : input.Normals[a]);
            }
            if (tangents.Count != 0)
            {
                N4 value = N4.Lerp(input.Tangents[a], input.Tangents[b], t);
                N3 xyz = new(value.X, value.Y, value.Z);
                if (xyz.LengthSquared() > 1e-16f) xyz = N3.Normalize(xyz);
                tangents.Add(new N4(xyz, t < .5f ? input.Tangents[a].W : input.Tangents[b].W));
            }
            if (colors.Count != 0) colors.Add(N4.Lerp(input.Colors[a], input.Colors[b], t));
            for (int channel = 0; channel < uv.Length; channel++)
                if (uv[channel].Count != 0) uv[channel].Add(N4.Lerp(input.UV[channel][a], input.UV[channel][b], t));
            edges.Add(key, index);
            return index;
        }

        var output = new int[input.Submeshes.Length][];
        var polygon = new int[4];
        for (int sub = 0; sub < output.Length; sub++)
        {
            int[] triangles = input.Submeshes[sub];
            if (triangles.Length % 3 != 0) throw new ArgumentException("Non-triangle topology");
            var indices = new List<int>(triangles.Length);
            for (int i = 0; i < triangles.Length; i += 3)
            {
                int size = 0;
                for (int edge = 0; edge < 3; edge++)
                {
                    int a = triangles[i + edge];
                    int b = triangles[i + (edge + 1) % 3];
                    if ((uint)a >= (uint)count || (uint)b >= (uint)count) throw new ArgumentException("Invalid index");
                    bool insideA = signed[a] <= 0;
                    bool insideB = signed[b] <= 0;
                    if (insideA) polygon[size++] = a;
                    if (insideA != insideB)
                    {
                        int intersection = Intersection(a, b);
                        if (size == 0 || polygon[size - 1] != intersection) polygon[size++] = intersection;
                    }
                }
                if (size > 1 && polygon[0] == polygon[size - 1]) size--;
                for (int k = 1; k < size - 1; k++)
                {
                    int a = polygon[0], b = polygon[k], c = polygon[k + 1];
                    if (a == b || b == c || c == a) continue;
                    if (N3.Cross(positions[b] - positions[a], positions[c] - positions[a]).LengthSquared() <= 1e-20f) continue;
                    indices.Add(a); indices.Add(b); indices.Add(c);
                }
            }
            output[sub] = indices.ToArray();
        }

        var uvOutput = new N4[uv.Length][];
        for (int i = 0; i < uv.Length; i++) uvOutput[i] = uv[i].ToArray();
        return new SouM38ClipMesh { Positions = positions.ToArray(), Normals = normals.ToArray(), Tangents = tangents.ToArray(), Colors = colors.ToArray(), UV = uvOutput, Submeshes = output };
    }

    static List<T> Stream<T>(T[] values, int count)
    {
        if (values.Length != 0 && values.Length != count) throw new ArgumentException("Vertex stream length mismatch");
        return new List<T>(values);
    }

    static bool Finite(N3 value) => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
}
