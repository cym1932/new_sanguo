# 武将能力认知模型（AbilityKnowledge）

玩家刚获得一名武将时并不了解他的真实能力，只能看到一个较宽的区间和一个较低的置信度。
每用他执行一次任务，玩家就更了解他：区间收窄、置信度上升；任务越复杂越难，学到的越多。

本模块只负责这一次“认知更新”的计算，不依赖 Godot，可被战斗、内政、任务系统直接调用。

- 代码：[AbilityKnowledge.cs](AbilityKnowledge.cs)
- 命名空间：`NewSanguo.GameLogic`

## 接口

```csharp
var before = AbilityEstimate.Unknown();          // 默认 [25,75]，置信 50%
var result = AbilityKnowledgeModel.Update(
    before,
    trueValue: 60,                               // 武将该项能力的真实值（玩家不可见）
    taskIntensity: TaskIntensity.Normal);        // 0~1

result.After        // 新的 (下界, 上界, 置信度)
result.After.ToDisplay();                        // "58（77%：43~68）" 可直接显示
```

按策划案的参数顺序（上界、下界、置信度、真实值、任务强度）也可直接调用：

```csharp
AbilityKnowledgeModel.UpdateByBounds(upper: 75, lower: 25, confidence: 0.5, trueValue: 60, taskIntensity: 0.5);
```

## 公式

记区间半宽 `h = (上界-下界)/2`、中点 `m`、置信度 `c`、任务强度 `t∈[0,1]`、真实值 `v`。

1. 信息增益：`g = min(BaseGain * t, MaxGainPerTask)`，默认 `g = 0.35t`。
2. 置信度：`c' = c + (1 - c) * g'`，其中 `g' = g / (1 + SurprisePenalty * 意外程度)`。
   每次任务消除剩余不确定性的 `g'` 比例，所以 `c` 单调上升、渐近上限（0.99）。
3. 区间收窄：`h' = h * (1 - ShrinkRate * g)`，下限为 `MinWidth/2`，且不会比原区间更宽。
4. 区间靠拢：`m' = m + (v - m) * RecenterWeight * g`。
5. 打脸重摆：若 `|v - m'| > h'`，则 `m' = v - sign(v-m') * SurprisePlacement * h'`，
   即把区间整体挪到“真实值在区间内、靠近外侧”的位置。

其中“意外程度”= 真实值超出原区间多远 ÷ 原半宽（0 表示在区间内，上限 3）。

## 参数

| 参数 | 默认 | 含义 |
| --- | --- | --- |
| `BaseGain` | 0.35 | 单位任务强度的信息增益 |
| `MaxGainPerTask` | 0.75 | 单次任务增益上限，防止一次任务就压到底 |
| `ShrinkRate` | 0.9 | 增益中用于收窄区间的比例 |
| `RecenterWeight` | 0.9 | 增益中用于把中点拉向真实值的比例 |
| `SurprisePlacement` | 0.7 | 打脸后真实值在区间内的相对位置，0 表示关闭重摆 |
| `SurprisePenalty` | 0.5 | 打脸时置信度增益的折扣强度，0 表示不折扣 |
| `MinWidth` | 2 | 区间宽度下限（保留一点不确定性） |
| `MaxConfidence` | 0.99 | 置信度上限 |

任务强度可用 `TaskIntensity` 里的档位：`Trivial=0.15`、`Easy=0.30`、`Normal=0.50`、`Hard=0.75`、`Extreme=1.00`，
或用 `TaskIntensity.FromStars(1..5)` 做星级映射。

## 实测曲线（默认参数）

起点 `[25,75]`、50%，真实值 60（在区间内），每次普通任务：

| 次数 | 区间 | 宽度 | 置信度 |
| --- | --- | --- | --- |
| 1 | 31~73 | 42 | 59% |
| 2 | 36~71 | 35 | 66% |
| 4 | 43~68 | 25 | 77% |
| 8 | 52~64 | 12 | 89% |
| 40 | 57~63 | 6 | 99% |

真实值 80（在区间外，第一次任务即被打脸重摆）：

| 次数 | 区间 | 置信度 |
| --- | --- | --- |
| 1 | 44~86 | 58% |
| 2 | 50~85 | 65% |
| 4 | 59~83 | 76% |
| 8 | 69~83 | 89% |

同样 4 次任务，难度不同带来的差别：

| 任务强度 | 区间 | 宽度 | 置信度 |
| --- | --- | --- | --- |
| 0.15 | 31~71 | 40 | 60% |
| 0.30 | 36~71 | 35 | 68% |
| 0.50 | 43~68 | 25 | 77% |
| 0.75 | 48~65 | 17 | 85% |
| 1.00 | 52~63 | 11 | 91% |

## 不变量（随机 2 万组输入验证通过）

- 区间宽度只减不增；
- 置信度只升不降，且始终 ≤ `MaxConfidence`；
- 上下界始终落在 `[AbilityMin, AbilityMax]`（默认 0~100）；
- 下界 ≤ 上界。

## 与游戏数据的关系

能力真实值来自 `武将数据/generals.json` 中每名武将的 `属性`（标准值/顶峰值/衰减等决定任意年龄的真实值）。
玩家认知 `AbilityEstimate` 应单独存档，按“武将 × 属性”各存一份，初始用 `AbilityEstimate.Unknown()`。
武将能力随年龄成长或衰减时，真实值变化会自然触发“打脸重摆”，认知会重新跟上来。
