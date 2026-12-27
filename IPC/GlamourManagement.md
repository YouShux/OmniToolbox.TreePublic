# 幻化管理手机接口

对应模块：更好的幻化管理（`BetterGlamourManagement`）。本组模块专用接口仅在该模块启用期间注册，沿用宿主模块授权，不列入宿主 `OmniToolbox.GetInfo()` 的 `supportedEndpoints`；每次调用前须检查 `HasFunction`。

模块本身不监听任何外部网络端口，也不承担远端身份认证；对接外部手机端或网页桥接服务时，外层网关须自行实施身份鉴权、访问限流与多用户会话隔离。

## 推荐异步接口

| IPC | 参数 | 返回内容 |
| --- | --- | --- |
| `Omni.Glamour.Management.V2` | `string requestJSON` | `Task<string>` |
| `Omni.Glamour.FrameCache.V2` | `string request`（格式 `frame:<方案 ID>`） | `Task<string>` |

`Management.V2` 会自动调度至 Framework 主线程执行，`FrameCache.V2` 直接读取托管帧缓存（支持从后台线程调用）。调用方须使用 `await` 等待，禁止在主线程同步阻塞。V2 接口统一返回以下 JSON 信封：

```json
{
  "schemaVersion": 1,
  "available": true,
  "error": null,
  "data": {
    "ok": true
  }
}
```

`data` 承载具体业务载荷；业务执行失败时 `data.ok` 为 `false`，且顶层与 `data` 内提供中文错误说明 `error`。部分操作仅负责向原生预览管线提交排队请求，返回 `ok=true` 不代表新装备模型已完成加载，需结合后续预览帧状态确认就绪。

## 操作动作（`action`）

`Management.V2` 请求体均包含 `action` 字段（总长度上限 65536 个字符），幻化方案统一通过稳定的 `id` 标识引用：

| `action` | 参数 / 用途说明 |
| --- | --- |
| `read` | 可选布尔值 `assets`（传 `false` 可省略静态图标图集资源），返回方案列表、当前选中项、套装列表与版本号 `revision` |
| `select` | `id`；选中指定方案并启动原生角色预览 |
| `search` | `kind`（`equipment` / `hair` / `glasses`）、`query`（最长 100 个字符），查询装备时另需整型槽位 `slot` |
| `preview-draft` | `id`、`revision`、`preset`；在不落盘的前提下预览未保存草稿 |
| `save` | `id`、`revision`、`preset`，可选 `gearsetIndices`（同时兼容旧单值字段 `gearsetIndex`）；保存方案修改 |
| `delete` / `apply` | `id`、`revision`；删除指定方案 / 在当前场景角色身上试穿该方案 |
| `restore` | 清除当前场景角色身上的试穿覆盖效果 |
| `import` | `text`（模块剪贴板导出文本）；导入并新建方案条目 |
| `import-website` | `data`（石之家页面提取结构，包含 `name` 与 `parts`）；校验物品后导入为新方案 |
| `export` | `id`；导出对应方案的剪贴板共享文本 `text` |
| `camera` | `id` 以及增量 `yaw` / `x` / `y` / `wheel`（滚轮单次限幅 `[-3, 3]`）；调用端应自行节流并合并手势增量 |
| `button` | `id`、`node`；点击原生预览控制按钮，仅接受节点 ID `32`、`33`、`34`、`35`（显示全部装备）、`37`（拔出或收回武器）、`38`（手柄角色阅览模式）、`39` |
| `frame` | `id`；在主线程主动采样并返回当前预览帧与状态 |
| `stop` | 释放远端预览租约；若游戏内本地幻化管理窗口仍打开，则保留本地预览 |

版本并发与套装绑定约束：

- `save`、`delete`、`apply`、`preview-draft` 必须携带最近一次快照返回的 `revision`（`revision` 同时绑定当前角色 `ContentID` 与全部方案摘要）；若另一端已修改方案或切换登录角色，接口会拒绝并提示刷新后重试。
- 请始终使用稳定方案 `id`，不得使用方案显示名称代替；`import` 与 `import-website` 会创建全新方案条目，不继承既有套装绑定。预设序列化字段与 `parts` 结构以 `GlamourClipboard.cs`、`GlamourRemote.cs` 实现为准。
- 职业套装绑定按当前登录角色的 `ContentID` 独立隔离：`read` 快照返回十进制字符串 `contentId`，每个方案的 `gearsetIndices` 为该角色绑定的套装索引数组（有效范围 `0` 至 `99`）。`save` 传入 `gearsetIndices` 时替换当前角色在该方案上的绑定（传空数组清空，省略则保持不变）；同一方案可绑定多个套装，同一角色的单个套装同一时刻只能关联一个方案，重新绑定会自动解除该套装在其他方案上的旧关联，且不影响账号下其他角色的绑定记录。
- 旧客户端单值字段 `gearsetIndex` 兼容规则：快照取当前角色绑定列表的首个索引（无绑定时为 `-1`）；保存时若传入与当前首个索引不同的值则替换为单套装绑定，传 `-1` 清空，原样回传首个索引则保留原有全部多套装绑定；请求同时包含 `gearsetIndices` 与 `gearsetIndex` 时以 `gearsetIndices` 为准。

## 预览帧拉取约定

1. 先调用 `select` 选中方案并激活 5 秒远端预览租约，随后按单路串行方式请求 `Omni.Glamour.FrameCache.V2`（参数为 `frame:<方案 ID>`）。
2. 返回的 `data` 包含 `image`（最高 720 像素高、目标约 30 FPS 的 JPEG Data URL）、帧序号 `serial`、`requestId`、`status`、`error`。`serial` 未变化时可跳过前端图像解码；预览模型尚未渲染就绪时 `image` 可能为空字符串；返回 `changed: true` 表示游戏内或另一端已切换选中方案，调用端应重新执行 `read` 同步快照。
3. 每次帧缓存读取都会自动续期 5 秒预览租约；用户离开远端页面时应主动发送 `stop`。同一会话同一时刻只允许保留一个在途取帧请求，禁止并发堆积轮询；连接断开时应采用退避重连策略。

## 旧版兼容接口

- `Omni.Glamour.Management.V1` 与 `Omni.Glamour.FrameCache.V1` 保留 `string -> string` 同步调用签名，不包裹 V2 信封；其中 `Management.V1` **仅允许在 Framework 主线程调用**，`FrameCache.V1` 读取托管帧缓存。
- `Omni.BetterGlamourPreview.List.V1`、`Status.V1`、`Request.V1`、`Frame.V1` 为旧版进程内原生预览接口；`Frame.V1` 回调传出的原生图形纹理指针属于瞬时借用句柄，仅允许在同步回调内按图形设备生命周期读取，严禁缓存裸指针异步访问或跨进程传递。远端画面传输请统一使用 V2 JPEG 帧缓存接口。

## 调用示例

```csharp
using System.Threading.Tasks;

var management = pluginInterface.GetIpcSubscriber<string, Task<string>>("Omni.Glamour.Management.V2");
if (management.HasFunction)
{
    var snapshot = await management.InvokeFunc("{\"action\":\"read\"}");
}
```
