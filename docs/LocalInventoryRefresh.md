# 刷新背包鸟包库存

在 StockMate 主窗口左下角点击「刷新背包鸟包库存」，或者通过 IPC 启动相同的操作。开启或关闭「自动打开传唤铃」均可使用。刷新期间可以点击「停止刷新」。完成或中断时，聊天栏会显示结果。

StockMate 依次打开背包和已解锁的陆行鸟鞍囊，复用玩家已经打开的窗口。普通和高级鞍囊在同一个界面中，按各自的容器读取，保留玩家选中的页签。背包 4 页、普通鞍囊 2 页、高级鞍囊 2 页分别整组提交。每页有 35 个物品格，全部格子为空时会清除该页的旧物品。任一页读取失败时保留该组原有缓存。

## 从其他插件调用

[可直接复制的 C# 示例](LocalInventoryRefreshClient.cs) 适用于国服 Dalamud API 15，依赖 System.Text.Json。示例使用 Framework 调度，约每 200 毫秒查询一次状态，收到 `Ready` 后当帧查询库存。调用方可传入与自己插件生命周期关联的取消令牌。不要在游戏线程调用 `.Wait()`、`.Result` 或循环等待。

```csharp
var items = await StockMateExample.LocalInventoryRefreshClient.RefreshAsync(
    pluginInterface, framework, new uint[] { 100, 101 }, cancellationToken);
foreach (var item in items)
{
    var nq = item.BagNq + item.SaddleBagNq;
    var hq = item.BagHq + item.SaddleBagHq;
    log.Information($"物品 {item.ItemId} 普通品质 {nq}，高品质 {hq}");
}
```

下表中的名称都需要加上 `StockMate.` 前缀。订阅类型表示 `pluginInterface.GetIpcSubscriber<...>(完整名称)` 中的泛型参数。除注明的 Action 外，均使用 `InvokeFunc`。JSON 字段采用 camelCase，状态值区分大小写。现有 `ApiVersion` 仍为 1，请用 `HasFunction` 检查新接口，并处理 StockMate 在调用期间卸载的异常。

| 名称 | 订阅类型 | 参数和返回值 |
| --- | --- | --- |
| `StartLocalInventoryRefresh` | `<string>` | 无参数，返回启动结果 JSON |
| `GetLocalInventoryRefreshStatus` | `<string, string>` | 传入原样的 `requestId` 字符串，返回进度 JSON |
| `CancelLocalInventoryRefresh` | `<string, bool>` | 传入自己的 `requestId`。首次受理取消返回 true，编号不匹配、已结束或重复取消返回 false |
| `QueryItems` | `<uint[], string>` | 传入物品基础 ID 数组，返回数量 JSON |
| `InventoryRevision` | `<long>` | 无参数，返回库存版本，角色未就绪或调用失败时为 0 |
| `EnsureLocalInventory` | `<string>` | 无参数，返回普通字符串，见下文 |
| `CancelLocalInventory` | `<object>` | 无参数，用 `InvokeAction()` 取消旧接口发起的补读，无返回值 |

### 启动与取消

```json
{
  "started": true,
  "requestId": "7be84cb7e382463ca6f65272e2ba827d",
  "status": "Pending",
  "message": "正在等待刷新库存。"
}
```

- 仅当 `started` 为 true 时保存 `requestId`，它是本次请求独有的字符串。启动只登记任务，后续由游戏帧推进。
- 同一时刻只受理一个任务。刷新、旧接口补读或其他自动任务进行中，后来的请求收到 `Busy`，不会排队。所有启动失败的返回值均为 `started=false` 和空编号。角色未就绪返回 `NotReady`，游戏环境受限返回 `Blocked`，启动异常返回 `Failed`。原因见 `message`。
- 只向 `CancelLocalInventoryRefresh` 传入自己成功取得的编号。无参数的 `CancelLocalInventory` 仍只处理 `EnsureLocalInventory` 的补读，防止旧调用方误停其他插件的主动刷新。侧栏可以停止当前主动刷新。
- 取消受理后继续查询，直到 `isRunning=false` 再启动其他任务。关闭时只操作可以确认由本次请求打开的窗口。玩家切换布局、手动关闭窗口或切换角色时，插件会停止操作。
- 背包和鞍囊阶段各限时 8 秒。读取会短暂等待并按约 150 毫秒的间隔重试。窗口恢复限时 2 秒，整体上限 20 秒。状态保留当前请求及最近 32 个已结束请求，插件重载后清空。

### 进度与结果

```json
{
  "requestId": "7be84cb7e382463ca6f65272e2ba827d",
  "status": "Ready",
  "isRunning": false,
  "step": "已结束",
  "message": "已刷新背包和鞍囊库存。",
  "playerBag": { "status": "Ready", "pagesRead": 4, "totalPages": 4, "message": "" },
  "saddleBag": { "status": "Ready", "pagesRead": 2, "totalPages": 2, "message": "" },
  "premiumSaddleBag": { "status": "Skipped", "pagesRead": 0, "totalPages": 2, "message": "未开通高级陆行鸟鞍囊。" }
}
```

| status | 含义与处理 |
| --- | --- |
| `Pending` | 已受理，等待游戏环境或下一帧 |
| `Running` | 正在打开窗口、读取、核对库存或恢复窗口。可展示 `step` |
| `Cancelling` | 已受理取消，正在恢复窗口 |
| `Ready` | 本次全部可用类别已读取，窗口处理完成，可立即查询缓存 |
| `PartialFailure` | 部分类别读取成功，其余类别失败或超时。按类别检查 `status` 和 `message` |
| `Cancelled` | 已取消。窗口恢复遇到问题时会在 `message` 中说明 |
| `TimedOut` | 等待开始、读取或恢复窗口超时 |
| `CharacterChanged` | 登出、角色切换或登录会话已变化，重新确认角色后再启动 |
| `Interrupted` | 切换地图、进入战斗、手动改变窗口，或收起窗口期间库存发生变化 |
| `Failed` | 窗口无法打开、执行异常或 IPC 读取状态失败 |
| `NotFound` | 编号无效、已过期或插件已重新加载 |

前三项的 `isRunning` 为 true。使用状态值做判断，`step` 和 `message` 是给玩家显示的中文。三个类别各自提供 `totalPages` 和本次已提交的 `pagesRead`。类别状态包括 `NotRead`（未读取）、`Waiting`（等待数据）、`Ready`（全部页面已提交）、`Skipped`（未解锁或未开通）和 `Failed`（读取失败）。只有完整提交后才计算页数。权限暂时无法确认时会等待，持续无法确认时任务失败并说明原因。

### 查询库存

确认同一个编号已经结束且状态为 `Ready` 后再调用 `QueryItems`。即使数量没有变化，编号仍能确认本次刷新已完成。`InventoryRevision` 可用于检测缓存变化，其他库存操作也可能改变版本。

- 返回对象的 `characterReady` 为 false 时请放弃本次结果。`hasFreshRetainerScan` 表示本次登录中雇员仓库的扫描情况，本地刷新不会启动雇员扫描。
- `items` 按请求顺序去重，忽略 ID 0。每个对象含 `itemId`、背包数量 `bagNq` 与 `bagHq`，以及普通和可用高级鞍囊的合计 `saddleBagNq` 与 `saddleBagHq`。NQ 和 HQ 分别统计。给出基础物品 ID 即可，无需增加 HQ 偏移。
- 其他字段沿用原有含义。`armory` 表示兵装库及装备栏持有情况，`retainerNq`、`retainerHq` 和 `retainers`（含 `name`、`nq`、`hq`）表示雇员库存，`retainerEquipped` 和 `glamourOrArmoire` 表示雇员已装备、投影台或收藏柜持有情况。
- 失败时仍可查到之前的库存。只在本次请求返回 `Ready` 时将所有可用类别视为本次已确认。查询返回当前角色此刻可用的实时数量或完整快照，不保存各请求对应的历史版本。

### 兼容已有插件

`EnsureLocalInventory` 直接读取背包，可复用未发生变更的完整鞍囊缓存，必要时打开鞍囊补读。调用方收到 `Pending` 时稍后再次调用同一接口。已有数据可用时返回 `Ready`，未解锁鞍囊时返回 `Unavailable`，角色、环境或其他任务暂时占用时返回 `Busy`，补读失败返回 `Failed`。需要用户主动要求重新打开窗口并确认库存时使用上述带编号的接口。

## 游戏内验证清单

1. 在远离传唤铃的地方分别开启、关闭自动打开传唤铃。调整到最小窗口，试用不同界面缩放、字体大小及长角色名，确认按钮等宽且文字完整，导航可以滚动。
2. 准备已有完整记录的角色，分别通过侧栏和示例启动。观察背包、鞍囊依次打开，完成后只收起本次打开的窗口。检查雇员列表没有打开，物品没有移动。
3. 分别验证未解锁鞍囊、仅有普通鞍囊、已开通高级鞍囊和高级权限停用。确认 `Ready`、各组页数、`Skipped` 原因与合计数量。
4. 切换三种背包布局，分别预先打开背包、鞍囊、两者，选择非首页或高级页签。检查结束及取消后原窗口、布局与页签。特别留意收起鞍囊时游戏是否连带收起背包。
5. 更改已知物品数量、取走最后一件、保持数量不变，逐次刷新。每次收到 `Ready` 立即用 `QueryItems` 核对 NQ 和 HQ。
6. 连续点击按钮，让两个插件同帧启动，验证仅一次受理。验证无效编号、旧编号、旧取消接口不会误停。等待窗口时、读取时和恢复时分别取消。
7. 在战斗、过场动画、雇员任务及其他自动任务期间启动。刷新中手动关闭窗口、切换页签、切换地图、登出或重新加载插件，检查提示、窗口归属与后续任务是否可再次启动。
8. 在数据加载较慢或出现阻塞子窗口时检查等待与超时，确认没有用空数据覆盖旧记录。再次调用旧接口，核对完整缓存可复用、必要时能够补读。
