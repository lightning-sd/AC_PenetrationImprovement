# Implementation details (1.0.0)

English | [简体中文](IMPLEMENTATION.cn.md)

Plugin.cs in this directory is the authoritative implementation. All runtime code, including the three front-clipping helper types, is contained in that file. Public-release preparation changed naming, versioning, log text, and build layout. Region formulas, state conditions, cache lifetimes, and default parameters were retained from the preceding source.

## Plugin identity and build

The BepInPlugin display name and assembly name are AC_PenetrationImprovement. Plugin.Version is the single source for the runtime version; LogPrefix and the Harmony instance ID use it. The csproj separately declares the package, assembly, and file versions. Future releases must update both locations.

The GUID remains SVS_PImp.Aicomi so existing settings continue to load and old and new packages are not identified as separate plugins. The namespace, output DLL, runtime meshes, and proxy objects have been renamed. Remove the old DLL from plugins; do not rely on load order to resolve duplicate installations.

The project targets net6.0 and uses BepInEx IL2CPP, Harmony, and Il2CppInterop. GameRoot points to the user's game installation. Framework references come from core; Il2Cppmscorlib and the Unity Core/Animation modules come from interop. References are not copied to the output. Previous builds compiled successfully but threw MissingMethodException at runtime, so Unity DLLs generated in another environment must not be mixed in.

## Hooks and frame sequence

| Hook | Responsibility |
| --- | --- |
| H.LookAtPenis.SetInfo / SetData / Load postfix | Capture the instance's resource association and animation metadata; provide the existing identification logs |
| H.HScene.Resource.LoadLookAtPenis postfix | Rewrite target aliases in 3P resources |
| Postfix on each instance overload of H.ProcBase.Initialize | Capture the actual HScene for CtrlFlag.LoopType reads |
| H.LookAtPenis.LateUpdate prefix | Clean up stale state, restore the previous correction, classify the target, and prepare the frame |
| H.LookAtPenis.LateUpdate postfix | Apply corrections to the native result and restore temporary target/helper changes |
| ILLGAMES.Rigging.IKProcAgain.LateUpdate postfix | Clean up instances absent from the current frame, then apply the sou_m_41 axial roll |
| H.HScene.Dispose postfix | Restore and clear runtime state |

In the standard path, Prefix temporarily moves the target so the game's LookAt solver uses the adjusted position. Postfix adds tip bending, lateral root alignment, and scaling. Target/helper restoration runs in finally. The next frame's Prefix restores the male pose captured before correction, preventing the previous output from becoming the next native input.

Dedicated length paths do not use the standard target offset. They read the current axis and endpoints after native LookAt LateUpdate finishes. “Post-IK” here means after that native solve; the sou_m_41 roll is deliberately delayed until after IKProcAgain.

This timing depends on the game's LookAt/IKProcAgain execution order. Other plugins that modify bones or hook ordering may affect the result.

## Standard region corrections

LookAtNullName identifies the runtime target. k_f_kokan_00, k_f_ana_00, and k_f_head_00 select the vaginal, anal, and oral branches respectively. Uncertain targets are skipped. IsTopStick, resource exclusions, and the branch's Enable setting are checked first.

In the standard path, male danBase and danTop come from LookAtPenis._danBase and _danTop. GetFemaleBones locates and caches female helper nodes, including Kokan01, Ana01, and Head03.

The shared reference length is PenisLength=0.2. The current standard vaginal/anal formula estimates depth as penetrationRaw=0.2-distance(target,danBase), with PenetrationRate=Clamp01(penetrationRaw/0.04). QuantizedDot maps the orientation dot product to -1, 0, or 1 using a 0.3 threshold. PenisOrientation is derived from the dot product of the root's forward direction and the target's up direction.

The basic vaginal/anal target offset is:

```text
(0, 0.04, (FineTune + CharacterOrientation * 0.0005) * PenisOrientation)
    * PenetrationRate
```

sou_m_24 adds another 0.025 to the Z term. sou_m_33 uses a separate older anatomical baseline: nativeZ is estimated from the distance between cf_s_ana and cf_j_kokan, with multiDepth and different depth weighting.

Postfix converts the root direction into target-local space and uses atan2 to calculate bending. The standard vaginal/anal baseline is 8.5°; sou_m_33 uses 26°. The result is symmetrically clamped using the relevant slider, multiplied by PenetrationRate, and applied as an additional local-X rotation on danTop. sou_m_24 uses half the vaginal slider value.

The oral branch estimates faceDepth from Head03 and adjusts entry depth and Y offset. Its bending calculation clamps correctedAngle minus 7°, then multiplies by the quantized orientation dot product and PenetrationRate. The three default limits are 40°, 20°, and 20° respectively.

ApplyBaseY adjusts root Y rotation using the reference point's X/Z direction in root-local space, with distance weighting and zero-vector checks. The vaginal branch prefers Kokan01, the anal branch uses EntryWorld, and the oral branch uses Head03. Tip size changes X/Y scale and sets Z to 1. The standard branch finally sets root local Z to 0, except for sou_m_57.

## 3P target normalization

Resource loading scans assets prefixed with 3p_m2f_. containsAnal checks every entry in an asset for k_f_ana_00, regardless of whether that entry is TopStick. Only TopStick entries are actually rewritten.

| Original alias | Destination |
| --- | --- |
| k_f_kosi02_03 | k_f_ana_00 |
| k_f_kosi02_00 | k_f_kokan_00 |
| k_f_kosi02_01 | Anal if containsAnal is true; vaginal otherwise |

The 3p_m2f_00_* family also receives a cross-table scan: if the family contains a vaginal target, the ambiguous alias is forced to the anal target. Writes are verified by reading back the value; there is no per-frame spatial-distance guessing. Unresolved ambiguous aliases are skipped at runtime. 3P 08 receives no penetration correction; 09 allows only confirmed anal phases.

## Animation-specific paths

| Resource | Conditions and behavior |
| --- | --- |
| tok_m_30 | Dynamic length compensation in LoopType 0/1/2 with oral Enable on; resets root local Z only in 1/2 |
| hou_m_52 | LoopType 0/1/2, or -1 while a current female clip contains S_Orgasm_IN/M_Orgasm_IN; uses oral Enable/Size |
| sou_m_38 | TopStick with a target resolved as vaginal; uses vaginal Enable/Size, dynamic length compensation, and front clipping |
| sou_m_41 | LoopType=-1 with valid current female clips outside the D_ series; adds 180° local-Z roll after FinalIK |
| sou_m_24 | Fixed Y offset, extra Z offset, and half the bending limit within the standard vaginal path |
| sou_m_33 | Separate vaginal target baseline and 26° bending baseline |
| sou_m_04, sou_m_79 | Current standard region path; older dedicated experiments are inactive |
| sou_m_57 | Retains standard correction but skips the final root local-Z reset |
| hou_m_04, hou_m_16, hou_m_23, hou_m_12 | Skip region corrections and use only the dedicated root local-Z reset |

Dedicated length branches find cf_j_dan101_00 and cf_j_dan109_00 through HScene->_hActorAll->HActor(Sex=0)->Animator. Female references are k_f_head_00 or k_f_kokan_00 under the Sex=1 Animator. This differs from reading the LookAt fields in the standard branch.

Dynamic length calculation:

```text
axis = nativeTop - nativeBase
nativeLength = |axis|
referenceLength = distance(nativeBase, femaleReference)  // fall back to nativeLength if unavailable
finalLength = max(nativeLength, referenceLength) + 0.04
finalTop = base + normalize(axis) * finalLength
```

Each frame saves the tip's local position and scale before modification and restores them before the next native solve. An excessively short axis causes the operation to be skipped. The source retains a fallback 1.24 multiplier path, but current dedicated conditions prioritize the +0.04 path above. There is no separate multiplier or extension slider in the UI.

## sou_m_38 mesh clipping

SouM38FrontClipDisplay calls GetComponentsInChildren<SkinnedMeshRenderer>(true) on the male Human.gameObject. It requires a unique active o_dankon renderer whose bones include both the current danBase and danTop.

After BakeMesh each frame, the native tip position before extension defines the clipping plane, and the native shaft direction defines its normal. These are transformed into mesh-local coordinates. SouM38PlaneClip creates intersections for triangles crossing the plane, interpolates positions, normals, tangents, colors, and UVs, preserves submeshes, and rejects degenerate triangles.

A proxy MeshRenderer displays the output using the source materials and property blocks. The original renderer is hidden with forceRenderingOff; its sharedMesh is not modified. On exit, object changes, exceptions, or scene teardown, the proxy and temporary meshes are destroyed and the source's previous forceRenderingOff value is restored. This is display-level clipping; it does not modify bone lengths or colliders.

## sou_m_41 and state restoration

sou_m_41 axial holding runs after IKProcAgain.LateUpdate. The dedicated Idle half turn has been removed. Active clips have weight greater than 0.0001. Enabling the plugin queues a start request without touching Unity transforms in the config callback. At the next Post-IK callback, if the current resource is sou_m_41 and LoopType=-1, holding starts from (0,0,0,1). Later frames follow the previous output until a known non--1 LoopType or resource exit. The existing known non--1 to -1 trigger is retained.

This test build uses the fixed parent-local identity quaternion (0,0,0,1). Entry-time capture of the final visible rotation has been removed. Resource exit, bone/parent replacement, dormant cleanup, or master disable clears the running holding state; the fixed reference remains unchanged.

Entering sou_m_41 from another resource with the first known LoopType=-1 also starts holding immediately. This is detected from the new session's first known loop observation, and also allows recovery after skeleton replacement or dormant cleanup. Enable, loop-transition, and resource-entry conditions in the same frame initialize the reference once; subsequent frames do not reset it.

Within that resource session, any known non--1 LoopType changing to -1 starts axial holding immediately on the transition frame, seeded from the fixed identity reference. Later frames use the previous output. Following AC_KeepLength RollPolicy.TransportTwist, the local-Z twist of inverse(reference)*native is removed by right multiplication. This preserves native forward and parent motion instead of copying reference X/Y or freezing an Euler Z value. Antiparallel forward axes use the reference up axis for a deterministic fallback. No additional Idle half turn is stacked while holding. Holding ends on a known non--1 LoopType or resource exit. The old OrgasmM_OUT/Drop, LookAt target loss, and LoopType skip-frame guards have been removed.

PostIkAxialRollState stores both pre-display and written rotations. The next LookAt Prefix restores only if the current value still matches the plugin write, preserving fresh animation input. Female IK consumes targets without this display correction. Each instance is processed once per frame even with multiple IKProcAgain callbacks.

Any active female clip containing case-sensitive D_ blocks stable axial holding from writing a rotation. Loop tracking continues while the previous holding output is preserved. Holding resumes when D_ disappears if the same -1 session is still active. No active clip also prevents holding writes. This gate does not change the existing ordinary vaginal correction branch.

FrameState stores target/helper snapshots, male rotation/scale snapshots, and length endpoints per LookAt instance. These belong to the current continuous solving sequence and must not be written back after an actor has been absent.

LastLookAtPrefixFrameByInstance tracks participation by frame. After IKProcAgain, absent instances are cleaned up and marked for a native settling frame on return. If IKProcAgain also stopped, the returning Prefix detects a frame gap or changed Transform identity and discards old snapshots without restoring the old quaternion. Existing length-branch transition guards for other actions remain in place.

Unity scene changes are detected by polling a scene signature. UnityAction scene events are not used because of delegate compatibility issues in this IL2CPP environment.

## Logging and maintenance

Detail Logging controls routine diagnostics. Animation ID Diagnostic retains SetData metadata and deduplicated state-signature output. Warning/Error behavior is unchanged; public-release preparation did not add a shared rate limiter, so persistent failures may still produce repeated messages.

Reflection accesses internal game fields. When adding compatibility logic, retain meaningful exception context. Do not treat cached snapshots as a fixed reference pose or confuse LookAt-field bone lookup with HActor Animator lookup. Keep future runtime functionality in Plugin.cs and retain the three angle defaults of 40/20/20.

Recommended in-game regression checks: all three standard targets and sliders; 3P 00/09; each dedicated resource; sou_m_41 with LoopType other than -1 -> an animation without a male actor -> sou_m_41 at LoopType=-1 Idle; D_ clip blocking; scene changes; and restoration when the master switch is toggled. Compilation does not replace these runtime checks.

