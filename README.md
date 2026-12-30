# OmniToolbox.TreePublic

Omni Toolbox 的公开功能模块源码与外部 IPC 开发接口文档。

本仓库承载“树树妙妙屋”中无需在线验证即可使用的公开内置模块，覆盖日常辅助、战斗提醒、物品工具、界面增强、自动化与系统优化能力，由 Omni Toolbox 宿主统一加载和管理，同时集中维护面向外部 Dalamud 插件与扩展模块的 IPC 接口规范。

## 安装与使用

1. 在 Dalamud 插件列表中安装并启用 **Omni Toolbox**，公开模块随宿主自动注册。
2. 在游戏聊天框输入 `/omni` 打开或关闭主窗口，前往“树树妙妙屋”浏览、搜索并按需开启模块或调整模块设置。
3. 常用快捷指令（完整指令可通过 `/omni 帮助` 查看）：
   - `/omni`：打开或关闭主窗口。
   - `/omni 搜索 <模块名称>`：按名称或关键词检索模块。
   - `/omni 开启/关闭/切换 <模块名称>`：切换指定模块开关并保存配置，例如 `/omni 开启 聊天框优化`。

## 模块分类

“树树妙妙屋”按功能用途与模块来源划分为以下分类：

| 分类 | `ModuleCategory` | 说明 |
| --- | --- | --- |
| 日常 | `Daily` | 跨服出行、房屋到期提醒、金碟与日常交互辅助 |
| 战斗 | `Combat` | 减伤与技能监控、血条盾值、目标高亮、宏重定向与多变迷宫辅助 |
| 物品 | `Item` | 副本掉落预览、分解增强、战利品窗口、物品整理与幻化管理 |
| 界面 | `Interface` | 界面高清化、状态栏排序、小地图增强、未解锁副本预览与队员招募界面优化 |
| 自动 | `Automation` | 自动生产、自动采集、自动刺鱼、重建伊修加德等分步自动化流程 |
| 系统 | `System` | 画面与帧率优化、光源调整、后台省电、自动内存清理、点卡保护与插件依赖环境管理 |
| 本地 | `Local` | 由用户在“插件设置 → 本地模块”中加载的本地 `.cs` / `.dll` 扩展模块 |
| 在线 | `Online` | 由用户在“插件设置 → 在线模块”中订阅公开 GitHub 清单安装的在线扩展模块 |

## 本地模块与在线模块扩展

除内置模块外，Omni Toolbox 支持按 **API 1** 模块契约加载外部扩展模块：

- **本地模块**：在“插件设置 → 本地模块”中填入本地 `.cs` 源码或 `.dll` 程序集路径即可加载（路径记录于 `TreeHouseLocal/LocalTreeModules.json`），支持单文件包含一个或多个 `OmniModuleBase` 模块，并提供一键重载与移除，适合本地功能开发与自用脚本。
- **在线模块**：在“插件设置 → 在线模块”中添加包含 `TreeHouseModules.json` 的公开 GitHub 仓库地址，经公开仓库校验与 `Sha256` 摘要核对后安装，并在“树树妙妙屋 → 在线”中手动启用。

本地与在线模块共用 `OmniModuleBase`、`[ModuleApiVersion(1)]`、`ModuleLocalization.Create` 多语言回退与 `FeatureLifetime` 资源托管机制。完整模块模板、默认 `global using`、编译依赖边界及 `TreeHouseModules.json` 清单规范见 [OmniToolbox.TreeHouseOnline](https://github.com/YouShux/OmniToolbox.TreeHouseOnline)。

## IPC 开发接口

供其他 Dalamud 插件及扩展模块查询数据、管理模块状态和调用 Omni Toolbox 能力。所有接口的调用约定、参数约束与返回字段见下表：

| 功能范围 | 文档 |
| --- | --- |
| 调用约定、执行资格、公共返回信封与变化通知 | [调用约定](IPC/调用约定.md) |
| 模块查询、启停控制与通用自动化操作 | [模块](IPC/模块.md) |
| 任务目录查询、前置评估与自动任务执行 | [自动任务](IPC/自动任务.md) |
| 角色库存、住宅容器快照与藏品收录进度 | [库存与收录](IPC/库存与收录.md) |
| 打开并置前物品信息窗口 | [物品信息](IPC/物品信息.md) |
| 水晶传送、跨界传送与副本坐标传送 | [传送](IPC/传送.md) |
| 跨容器物品存取与容器缓存刷新 | [自动存取](IPC/自动存取.md) |
| 雇员探险收派、取金币、水晶上架与自动改价 | [自动雇员](IPC/自动雇员.md) |
| 市场板搜索购买与 NPC 商店来源查询购买 | [交易](IPC/交易.md) |
| 自动副本前置保障、自动交军票与自动开启宝箱 | [自动副本保障](IPC/自动副本保障.md) |
| 自动修理、自动精制魔晶石与最强装备增强 | [装备维护](IPC/装备维护.md) |
| 实时求解自动制作、批量控制、状态与产出结果查询及完成通知 | [自动生产](IPC/自动生产.md) |
| 宏重定向规则查询与外部 ACR 施法协同 | [宏重定向](IPC/宏重定向.md) |
| 幻化方案同步、原生角色预览与手机端帧缓存 | [幻化管理](IPC/GlamourManagement.md) |
| 国服狩猎共享快照查询与实时事件流订阅 | [狩猎](IPC/狩猎.md) |

## 相关仓库与文档入口

| 仓库 | 说明 |
| --- | --- |
| [OmniToolbox.Common](https://github.com/YouShux/OmniToolbox.Common) | 模块抽象契约、配置系统、`OmniLoc` 本地化、原生 UI 封装与共享控件 |
| [TreeTools](https://github.com/YouShux/TreeTools) | 宿主运行时、`FeatureLifetime` 生命周期、`TaskHelper` 任务队列与通用互操作基础设施 |
| [OmniToolbox.Localizations](https://github.com/YouShux/OmniToolbox.Localizations) | 本体、公共控件与内置模块的简、繁、英、韩、日五语种 XLIFF 官方词库及校验工具说明 |
| [OmniToolbox.TreeHouseOnline](https://github.com/YouShux/OmniToolbox.TreeHouseOnline) | 在线与本地模块开发指南、可运行示例代码与 `TreeHouseModules.json` 发布清单示例 |
