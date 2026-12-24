<div align="center">

  <h1>StockMate</h1>
  <h5>面向国服 FF14 的制作材料库存管理插件</h5>
  <img src="images/icon.png" alt="StockMate Logo" width="180" />

<p>
  <a href="https://github.com/pearl-eye/StockMate/releases"><img alt="最新版本" src="https://img.shields.io/github/v/release/pearl-eye/StockMate?display_name=release&label=%E6%9C%80%E6%96%B0%E7%89%88%E6%9C%AC&style=for-the-badge&color=C8A96E" /></a>
  <a href="https://github.com/pearl-eye/StockMate/releases"><img alt="累计下载" src="https://img.shields.io/github/downloads/pearl-eye/StockMate/total?label=%E7%B4%AF%E8%AE%A1%E4%B8%8B%E8%BD%BD&style=for-the-badge&color=2EA043" /></a>
  <a href="https://github.com/pearl-eye/Dalamud-Plugins-CN"><img alt="Dalamud CN API 15" src="https://img.shields.io/badge/Dalamud%20CN-API%2015-3B82F6?style=for-the-badge" /></a>
  <a href="https://github.com/pearl-eye/StockMate/actions/workflows/build.yml"><img alt="构建状态" src="https://img.shields.io/github/actions/workflow/status/pearl-eye/StockMate/build.yml?branch=main&label=%E6%9E%84%E5%BB%BA%E7%8A%B6%E6%80%81&style=for-the-badge" /></a>
</p>

<p>
  <sub>检索雇员仓库、玩家背包与陆行鸟包中的制作材料，结合十类获取来源与半成品子配方递归分析给出保留建议，支持跨雇员安全合并堆叠与五重保护批量清理。</sub>
</p>

</div>

## 下载使用

1. 打开 **Dalamud 设置 → 插件→第三方插件**，填入以下仓库链接并保存：
   ```text
   https://raw.githubusercontent.com/pearl-eye/Dalamud-Plugins-CN/main/repo.json
   ```
2. 打开 **Dalamud 插件安装器**，搜索并安装 `StockMate`。
3. 使用 `/stockmate` 打开主界面。

## 核心功能

| 功能模块 | 说明 |
| --- | --- |
| **库存视图** | 独立分页浏览「雇员库存」「背包」「陆行鸟包」「高级陆行鸟包」 |
| **来源显示** | 覆盖金币直购、随时/限时采集、特殊货币、怪物掉落、潜水艇/飞空艇、雇员探索、副本、分解/精选、园艺十类获取 |
| **材料用途** | 查看任意材料参与的全部制作配方、对应最高版本与秘籍需求，快速判断老材料是否仍值得占用仓库 |
| **白名单与版本预设** | 支持按当前版本战职/生产采集绿装、爆发药等预设一键递归展开配方材料加白，也支持全物品库检索与按食物配方加白 |
| **智能分仓整理** | 支持组合式规则块与拖拽分配雇员，提供「背包一键归位到雇员」「跨雇员自动重整」与「雇员整仓对换（同步对换原生备注与规则归属）」，搬运或对换完成后支持自动调用游戏自带整理 |
| **分散堆叠合并** | 按物品真实堆叠上限识别跨雇员/跨容器分散堆叠与同容器余量；支持自定义汇入目标、一键跨雇员自动合并，并为老版本材料提供带二次确认的「降质合并」开关 |
| **成就收藏柜** | 检索已达成的全部 192 个道具奖励成就（含 94 个可入收藏柜与 98 个坐骑/宠物等），支持收藏柜/投影台与雇员穿戴状态检测、每行一键定位成就与失物管理人分页筛选回购指引 |

## 反馈与建议

如遇到使用问题、来源判定偏差或新功能建议，欢迎在 [Issues](https://github.com/pearl-eye/StockMate/issues) 中反馈。

## 免责声明

- 本项目为第三方辅助工具，与 `SQUARE ENIX`、`盛趣游戏` 均无附属关系。
- 使用任何第三方工具均可能伴随潜在风险，请自行评估并承担相应后果。
- 本项目由个人业余维护，不承诺对所有游戏版本更新或特殊环境提供即时支持。

---

<div align="center">
  <sub>Final Fantasy XIV © SQUARE ENIX CO., LTD. / 盛趣游戏。<br />本项目仅为社区维护的第三方工具，由 <a href="https://github.com/pearl-eye">pearleye</a> 维护</sub>
</div>
