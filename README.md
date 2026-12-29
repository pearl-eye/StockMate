<div align="center">

  <h1>StockMate</h1>
  <h5>面向国服 FF14 的制作材料库存管理插件</h5>
  <img src="images/icon.png" alt="StockMate Logo" width="180" />

<p>
  <a href="https://github.com/pearl-eye/StockMate/releases"><img alt="最新版本" src="https://img.shields.io/github/v/release/pearl-eye/StockMate?display_name=release&label=%E6%9C%80%E6%96%B0%E7%89%88%E6%9C%AC&style=for-the-badge&color=C8A96E" /></a>
  <a href="https://github.com/pearl-eye/StockMate/releases"><img alt="累计有效插件 ZIP 下载量（含已记录历史版本）" src="https://img.shields.io/badge/dynamic/json?url=https%3A%2F%2Fraw.githubusercontent.com%2Fpearl-eye%2FDalamud-Plugins-CN%2Fmain%2Fdownload-history.json&amp;query=%24.counts.StockMate&amp;label=%E7%B4%AF%E8%AE%A1%E4%B8%8B%E8%BD%BD&amp;style=for-the-badge&amp;color=2EA043" /></a>
  <a href="https://github.com/pearl-eye/Dalamud-Plugins-CN"><img alt="Dalamud CN API 15" src="https://img.shields.io/badge/Dalamud%20CN-API%2015-3B82F6?style=for-the-badge" /></a>
  <a href="https://github.com/pearl-eye/StockMate/actions/workflows/build.yml"><img alt="构建状态" src="https://img.shields.io/github/actions/workflow/status/pearl-eye/StockMate/build.yml?branch=main&label=%E6%9E%84%E5%BB%BA%E7%8A%B6%E6%80%81&style=for-the-badge" /></a>
</p>

</div>

## 安装与启动

需要已安装支持 API 15 的 Dalamud 国服环境。

1. 在 **Dalamud 设置 → 插件 → 第三方插件** 添加并保存仓库地址。
   ```text
   https://raw.githubusercontent.com/pearl-eye/Dalamud-Plugins-CN/main/repo.json
   ```
2. 打开 **Dalamud 插件安装器**，搜索并安装 `StockMate`。
3. 输入 `/stockmate` 打开主窗口。

## 核心功能

| 功能模块 | 说明 |
| --- | --- |
| **库存与用途** | 浏览雇员、背包及两类陆行鸟包，查看材料来源、制作用途和保留建议 |
| **刷新背包鸟包库存** | 点击主窗口左下角的按钮，重新读取背包与可用鞍囊。其他插件可通过 [IPC 主动刷新并查询数量](docs/LocalInventoryRefresh.md) |
| **白名单** | 按物品、配方或版本预设添加永久保护，可递归展开所需材料 |
| **分仓整理** | 按规则将背包物品归位、跨雇员重整或整仓对换，可同步对换备注和规则归属 |
| **堆叠合并** | 跨雇员或容器合并分散堆叠，支持指定汇入目标和可选的降质合并 |
| **扫描与清理** | 打开传唤铃后可扫描全部雇员仓库，npc商店售卖和丢弃提供二次确认与四重保护 |
| **成就收藏柜** | 查看已达成成就的道具奖励和持有状态，定位成就或查阅失物管理人回购指引 |

## 反馈与建议

如遇到使用问题、来源判定偏差或新功能建议，欢迎在 [Issues](https://github.com/pearl-eye/StockMate/issues) 中反馈。

## 免责声明

- StockMate 由个人维护，与 SQUARE ENIX、盛趣游戏无附属关系。
- 请自行评估第三方插件的使用风险。游戏更新与特殊环境的支持时间视维护进度而定。

---

<div align="center">
  <sub>Final Fantasy XIV © SQUARE ENIX CO.LTD. / 盛趣游戏。<br />本项目仅为社区维护的第三方工具，由 <a href="https://github.com/pearl-eye">pearl-eye</a> 维护</sub>
</div>
