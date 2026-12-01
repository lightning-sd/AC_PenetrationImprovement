# 实现机制（1.0.0）

简体中文 | [English](IMPLEMENTATION.en.md)

本文以同目录 Plugin.cs 为准。所有运行时代码，包括前端裁切的三个辅助类型，均放在该文件内。该发布整理仅调整命名、版本、日志文字及构建布局；区域公式、状态门控、缓存生命周期和默认参数沿用整理前源码。

## 插件身份与构建

BepInPlugin 的显示名和程序集名为 AC_PenetrationImprovement。Plugin.Version 是运行时版本唯一来源，LogPrefix 和 Harmony 实例 ID 使用此常量。csproj 同步声明 NuGet/程序集/文件版本；今后升版需同时修改两处。

GUID 保留 SVS_PImp.Aicomi，用于继续加载已有配置并避免把新旧包识别成两个不同插件。命名空间、输出 DLL、动态网格和代理对象名称已改名。旧 DLL 仍须从 plugins 移除，不能依靠加载顺序处理重复安装。

项目目标为 net6.0，使用 BepInEx IL2CPP、Harmony 和 Il2CppInterop。GameRoot 指向用户的游戏安装，core 引用框架，interop 引用 Il2Cppmscorlib 和 Unity Core/Animation 模块。引用不复制到输出。曾出现“编译通过、运行 MissingMethodException”的情况，因此不能混用其他生成环境的 Unity DLL。

## Hook 与每帧顺序

| Hook | 责任 |
| --- | --- |
| H.LookAtPenis.SetInfo / SetData / Load 后置 | 捕获实例对应资源和动画元数据；提供原有动画识别日志 |
| H.HScene.Resource.LoadLookAtPenis 后置 | 修改 3P 资源中的目标别名 |
| H.ProcBase.Initialize 各实例重载后置 | 保存真实 HScene，读取 CtrlFlag.LoopType |
| H.LookAtPenis.LateUpdate 前置 | 清理跨帧残留、恢复上次修正、分类目标、准备本帧 |
| H.LookAtPenis.LateUpdate 后置 | 使用原生结果追加修正，并恢复临时目标/辅助节点 |
| ILLGAMES.Rigging.IKProcAgain.LateUpdate 后置 | 清理未参与本帧的实例，再处理 sou_m_41 轴向翻转 |
| H.HScene.Dispose 后置 | 恢复并清空运行时状态 |

普通路径在 Prefix 暂时移动目标，让游戏自身的 LookAt 求解使用修正后的目标；Postfix 追加末端弯曲、根部横向对齐和缩放。目标与 helper 的恢复放在 finally 路径，男性修正前姿态由下一帧 Prefix 恢复，避免把上次结果当作新的原生输入。

长度专用路径不使用普通目标偏移，而在原生 LookAt LateUpdate 完成后读取当前轴和端点。这里的 Post-IK 指该原生求解完成；sou_m_41 的翻转则特意延迟到 IKProcAgain 后。

该时序依赖游戏中 LookAt 与 IKProcAgain 的执行顺序；其他修改骨骼或 Hook 顺序的插件可能影响结果。

## 普通区域修正

运行时目标由 LookAtNullName 识别。k_f_kokan_00、k_f_ana_00、k_f_head_00 分别进入阴道、肛门、口腔分支；不确定目标会跳过。先检查 IsTopStick、资源排除和分支 Enable。

普通路径男性 danBase、danTop 来自 LookAtPenis 的 _danBase、_danTop。女性辅助节点由 GetFemaleBones 查找并缓存，包括 Kokan01、Ana01、Head03 等。

共同参考长度 PenisLength=0.2。阴道/肛门当前普通公式以 penetrationRaw=0.2-distance(target,danBase) 估计深度，PenetrationRate=Clamp01(penetrationRaw/0.04)。方向点积通过 QuantizedDot 的 0.3 阈值归为 -1、0、1；PenisOrientation 根据根部 forward 与目标 up 的点积构造。

阴道/肛门普通目标偏移基本形式：
```text
(0, 0.04, (FineTune + CharacterOrientation * 0.0005) * PenisOrientation)
    * PenetrationRate
```
sou_m_24 在 Z 项额外加 0.025。sou_m_33 使用独立的旧解剖基准公式：由 cf_s_ana 与 cf_j_kokan 距离估计 nativeZ，使用 multiDepth 和不同深度权重。

Postfix 将根部方向换算到目标局部空间，由 atan2 求弯曲量。阴道和肛门常规基准为 8.5°，sou_m_33 为 26°；按对应滑块对称 Clamp 后乘 PenetrationRate，作为 danTop 的局部 X 旋转增量。sou_m_24 使用阴道滑块值的一半。

口腔分支根据 Head03 估算 faceDepth，修正入口深度和 Y 偏移。弯曲计算为 correctedAngle 减 7° 后 Clamp，再乘量化方向点积与 PenetrationRate。三个上限默认分别为 40°、20°、20°。

ApplyBaseY 用参考点在根部局部空间的 X/Z 方向修正根部 Y 角，带距离权重及零向量检查。阴道优先使用 Kokan01，肛门使用 EntryWorld，口腔使用 Head03。末端大小修改 X/Y 缩放、Z 设为 1。普通分支最后将根部局部 Z 设为 0，sou_m_57 跳过这一步。

## 3P 目标正规化

加载资源时扫描 3p_m2f_ 资产。containsAnal 检查同一资产的所有条目是否含 k_f_ana_00，不要求该条目是 TopStick；实际改写只作用于 TopStick 条目。

| 原别名 | 目标 |
| --- | --- |
| k_f_kosi02_03 | k_f_ana_00 |
| k_f_kosi02_00 | k_f_kokan_00 |
| k_f_kosi02_01 | containsAnal 为真时为肛门，否则为阴道 |

3p_m2f_00_* 家族另做跨表扫描：家族含阴道目标时，模糊别名强制指向肛门。写入后读回确认，不按每帧空间距离猜测。运行时若仍残留模糊别名则跳过。3P 08 不执行插入修正，09 只允许确认的肛门阶段。

## 专用动画路径

| 资源 | 条件与行为 |
| --- | --- |
| tok_m_30 | LoopType 0/1/2 且口腔 Enable 开启时动态长度补偿；仅 1/2 清零根部局部 Z |
| hou_m_52 | LoopType 0/1/2，或 -1 且女性当前 clip 包含 S_Orgasm_IN/M_Orgasm_IN；使用口腔 Enable/Size |
| sou_m_38 | TopStick 且目标解析为阴道，使用阴道 Enable/Size、动态长度补偿及前端裁切 |
| sou_m_41 | LoopType=-1 且女性当前有效 clip 不属于 D_ 系列时，FinalIK 后追加局部 Z 180° |
| sou_m_24 | 普通阴道路径的固定 Y 偏移、额外 Z 偏移与半幅弯曲上限 |
| sou_m_33 | 独立阴道目标基准和 26° 弯曲基准 |
| sou_m_04、sou_m_79 | 当前普通区域路径；旧专用试验不启用 |
| sou_m_57 | 普通修正保留，跳过末尾根部局部 Z 清零 |
| hou_m_04、hou_m_16、hou_m_23、hou_m_12 | 跳过区域修正，仅走专用根部局部 Z 清零 |

专用长度分支通过 HScene->_hActorAll->HActor(Sex=0)->Animator 查找 cf_j_dan101_00 与 cf_j_dan109_00。女性参考通过 Sex=1 Animator 查找 k_f_head_00 或 k_f_kokan_00。它与普通分支的 LookAt 字段取骨路径不同。

动态长度算法：
```text
axis = nativeTop - nativeBase
nativeLength = |axis|
referenceLength = distance(nativeBase, femaleReference)  // 无参考时回退 nativeLength
finalLength = max(nativeLength, referenceLength) + 0.04
finalTop = base + normalize(axis) * finalLength
```
每帧保存改动前的末端局部位置和缩放，在下一次原生求解前恢复。轴过短则跳过。保留源码中的 1.24 倍备用路径，但当前专用门控优先进入上述 +0.04 路径，UI 没有独立倍率或延长量滑块。

## sou_m_38 网格裁切

SouM38FrontClipDisplay 从男性 Human.gameObject 调用 GetComponentsInChildren<SkinnedMeshRenderer>(true)，要求唯一活动 o_dankon 渲染器，并验证 bones 中同时包含当前 danBase/danTop。

每帧 BakeMesh 后，以扩展前原生 tip 为平面位置、原生轴方向为法线，转换到网格局部坐标进行裁切。SouM38PlaneClip 对跨平面三角形生成交点，插值顶点、法线、切线、颜色和 UV，保留子网格并排除退化三角形。

输出网格由代理 MeshRenderer 显示，沿用材质和属性块；源渲染器通过 forceRenderingOff 隐藏，原 sharedMesh 不修改。退出条件、对象变化、异常或场景结束时销毁代理及临时 Mesh，并恢复源渲染器先前的 forceRenderingOff。它是显示层裁切，不修改骨骼长度或碰撞体。

## sou_m_41 与状态恢复

sou_m_41 的轴向保持在 IKProcAgain.LateUpdate 后执行。Idle 专属 180° 滚转已删除；有效 Clip 的权重阈值为 0.0001。开启插件的配置回调只记录待启动标记，不操作 Unity 骨骼；下一次 Post-IK 消费该标记，若当前为 sou_m_41 且 LoopType=-1，立即以固定参考 (0,0,0,1) 启动保持。之后每帧使用上一帧输出，直到 LoopType 变为其他已知值或退出资源。其他已知 LoopType → -1 的启动条件继续保留。

当前测试版固定使用父级局部坐标系中的单位四元数 (0,0,0,1) 作为轴向参考，已移除进入 sou_m_41 时自动采集最终可见旋转的逻辑。退出资源、骨骼/父骨骼变化、离场清理或关闭总开关时清除运行中的逐帧保持状态；固定参考本身不变。

从其他动画直接进入 sou_m_41 且第一个可读 LoopType 为 -1 时，也会立即启动固定参考保持。实现上以新资源会话的首次已知 LoopType 观测识别，骨架重建或离场清理后也可重新启动；同帧的插件开启、LoopType 切换、资源进入条件合并为一次初始化，后续不会每帧重置参考。

在同一次 sou_m_41 会话内，检测到任意已知非 -1 LoopType → -1，立即在该帧从固定单位四元数参考提取轴向朝向；后续使用上一帧输出作为参考。该过程采用 AC_KeepLength 的 RollPolicy.TransportTwist 思路：从 inverse(reference)*native 中分解本地 Z twist，再从 native 右乘移除它。仅更改绕当前指向轴的旋转，保留每帧 native 的 forward 和父级运动；不直接复制参考的 X/Y，也不将 Euler Z 固定为某个数值。反向指向使用参考 up 轴确定回退分支。保持期间不再额外叠加 Idle 180°，直到 LoopType 变为其他已知值或退出资源。旧的 OrgasmM_OUT/Drop、LookAt 目标丢失及 LoopType 跳帧保护已移除。

PostIkAxialRollState 保存显示修正前后的根部旋转。下次 LookAt Prefix 仅在当前旋转仍等于上次写入值时恢复快照，避免覆盖刚更新的原生动画输入；女性 IK 消费的目标不携带该显示层改动。每个实例每帧只执行一次显示修正，防止多个 IKProcAgain 重复调用。

任一有效女性 Clip 含大小写敏感的 D_ 时，轴向参考保持不写入旋转。阻断期间继续追踪 LoopType，但冻结上一帧保持参考；D_ 消失且仍处于同一次 -1 时，恢复轴向保持。读不到有效 Clip 时也不写入轴向保持修正。该阻断不改变通用阴道分支的既有处理。

FrameState 按 LookAt 实例记录目标、helper、男性旋转/缩放和长度端点快照；这些数据只属于当前连续求解过程，不能跨离场间隔重新写回。

LastLookAtPrefixFrameByInstance 记录参与帧。IKProcAgain 后清理本帧未参与的实例并标记重返时需要原生稳定帧。如果缺席期间连 IKProcAgain 都未运行，重返 Prefix 用帧间隔或 Transform 身份变化检测残留，直接丢弃旧快照，不恢复旧四元数，并让游戏独立求解一帧。其他动作既有的长度分支切换保护继续保留。

Unity 场景通过签名轮询检测；未采用 UnityAction 场景事件，以避开此 IL2CPP 环境的委托兼容问题。

## 日志与维护

Detail Logging 控制常规诊断；Animation ID Diagnostic 保持 SetData 元数据及状态签名去重输出。异常 Warning/Error 沿用既有行为；本次整理未新增统一限频器，因此持续异常仍可能重复输出。

反射用于读取游戏内部字段。新增兼容逻辑应保存实际异常上下文；不要把缓存快照当作固定姿态，也不要混淆普通 LookAt 字段与 HActor Animator 的取骨来源。后续功能继续在 Plugin.cs 内实现，保持三个角度默认值为 40/20/20。

建议游戏内回归：三个普通目标及滑块、3P 00/09、各专用资源、sou_m_41 非 -1→无男性动作→sou_m_41 -1 Idle、D_ clip 阻断、切场景和总开关恢复。编译验证不能替代这些运行时检查。

