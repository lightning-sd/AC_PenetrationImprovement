# AC_PenetrationImprovement

简体中文 | [English](README.md)

Aicomi 的 BepInEx 6 IL2CPP 插件，版本 **1.0.0**。

用于改善部分 H 动画中男性器官的对齐、弯曲和穿模表现，并处理特定动作的长度、旋转及切换后的姿态残留问题。实际效果会受到角色体型、身体模型及其他姿态插件的影响。

## 动机

Aicomi 的部分原生 H 动画会将男性器官末端约束在女性身体的入口目标附近。因此，在使用解码模型后，某些动作会出现不自然的伸缩、旋转，或末端持续露在体外等现象。本插件旨在改善这些表现，让动作衔接和插入效果更加自然。

## 机制

本插件基于前作 SVS 的 SVS_PenetrationImprovement 插件思路，结合目标位置修正、自适应长度计算和弯曲算法，改善插入时的对齐与形变。同时参考并移植了 Aicomi 插件 AC_KeepLength 的前端网格裁切功能，用于减少特定动作中的穿模，并加入动作切换与姿态恢复处理，提高运行稳定性。

## 功能

- 分别调整阴道、肛门、口腔目标的对齐、弯曲幅度、位置微调和末端粗细。
- 根据动作和状态修正轴向旋转，减少不自然的扭转。
- 对特定动作自动执行原生 IK 后的长度补偿。
- 在特定动作中动态裁去越过原生末端平面的前端网格，减少穿模。
- 换动作、角色暂时离场和场景结束时恢复或清理临时状态，减少旧姿态残留。

## 环境依赖

- BepInEx 6 IL2CPP：安装后至少启动一次游戏，以生成 interop。
- BepInEx Configuration Manager：用于显示插件配置界面；如需在游戏内使用滑块，请安装兼容版本。

## 安装与使用

1. 确认游戏已满足上述环境依赖。
2. 关闭游戏，将安装包中的 `AC_PenetrationImprovement.dll` 放入 `BepInEx/plugins`。若 `BepInEx/plugins` 内有本插件的旧版 DLL，请将其移出 `BepInEx/plugins`（包括其子目录），确保只安装一份本插件。
3. 启动游戏，打开 BepInEx Configuration Manager，在面板中找到 `AC_PenetrationImprovement`。面板快捷键由配置管理器决定。
4. 进入 H 动画后，根据实际表现调整下面的选项。

## 配置界面

![UI](figures/UI.png)

`General > Enable Plugin` 是总开关，默认开启。

以下三个分组分别控制对应目标：Vagina Penetration（阴道）、Anal Penetration（肛门）、Mouth Penetration（口腔）。

| 选项 | 用途 | 阴道默认 | 肛门默认 | 口腔默认 |
| --- | --- | --- | --- | --- |
| Enable | 开启该区域修正 | 开 | 开 | 开 |
| Bending Mechanics | 开启普通分支的弯曲修正 | 开 | 开 | 开 |
| Bending Angle Limit | 弯曲修正的对称上下限，范围 0–90° | ±40° | ±20° | ±20° |
| Fine Tune | 沿该分支目标轴微调位置 | 0 | 0 | 0 |
| Penis Size | 末端横向缩放，范围 0.5–2 | 1 | 1 | 0.87 |

Fine Tune 的范围：阴道为 -0.1 ~ 0.4，肛门和口腔为 -0.1 ~ 0.1。数值使用游戏坐标单位，并非现实中的厘米。角度滑块限制的是插件追加的弯曲修正幅度，实际修正量还受插入深度等因素影响。

部分动作使用专门的长度或旋转处理，不一定响应所有滑块。

Debugging：

- Detail Logging：详细运行日志，默认关闭，排错时开启；可能输出大量逐帧信息。
- Animation ID Diagnostic：动画资源、状态和场景识别日志，默认关闭。

日志位于 `BepInEx/LogOutput.log`。反馈问题时，请提供动画 ID、LoopType（如已知）、复现步骤及相关日志。

## 从源码构建

需要 Windows、.NET 6 SDK（或支持构建 net6.0 的 SDK），以及已配置 BepInEx 的 Aicomi 安装目录。

在仓库目录打开 PowerShell，将下方路径替换为自己的游戏目录后运行：

```powershell
.\Build.ps1 -GameRoot "D:\Games\Aicomi"
```

也可设置 `AICOMI_GAME_ROOT` 环境变量后运行 `Build.ps1`。生成文件为 `artifacts/AC_PenetrationImprovement.dll`，脚本不自动安装。构建时使用的 Unity 程序集必须来自该游戏的 `BepInEx/interop`，不能替换为其他 Unity 安装目录中的 DLL。

源码与开发者说明位于 `src/`；历史试验的精简记录见 `HISTORY.md`，来源与许可说明见 `THIRD_PARTY_NOTICES.md`。安装包仅包含 DLL、用户说明及来源说明；开发相关文件请查看源码包。

