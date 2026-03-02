# Copilot Instructions

## Project Guidelines
- User wants AI personalities: left player conservative, across player aggressive, right player balanced.
- Prefer JSON line protocol STATE|<json>, send only own hand plus others' hand counts, host triggers START, and server-side AI should mirror client AI for easy upgrades.
- Control the online client cursor fully locally (ignore server cursor), including highlighting the last drawn tile and placing the cursor on the newest tile after draws.
- 隐私遮罩效果偏好：全屏滚动显示，内容使用真实C#代码风格，行首靠左。
- 隐私遮罩交互偏好：允许按W开启/关闭遮罩，无论是否为本家出牌回合；在首页、非本家回合和初始发牌阶段也要允许按W进入；仅在本家出牌回合允许按W退出；遮罩内也用W退出；退出后应立即恢复原游戏画面而非黑屏，且避免因阶段休眠导致W失效。
- 隐私遮罩开启后游戏逻辑不能暂停，需在对局继续运行时仍可显示遮罩，尤其局域网和互联网模式。

## Mahjong Rules
- 花牌不能用于吃/碰/杠他人出牌（含 AI）
- 花牌不能用于杠（自摸也不行）
- 胡牌允许用花牌完成顺/刻/将
- 点炮时若用花牌组合成胡应提示/自动结算