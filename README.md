# RaceEngineer · 赛车遥测车队工程师

给 Forza Motorsport（2023）用的"无线电工程师"：每跑完一圈，把这一圈和上一圈、历史个人最佳逐弯对比，
用中文语音说一两句最值得改的地方，同时在透明浮层上显示。设计文档见
[docs/design/2026-12-19-race-engineer-design.md](docs/design/2026-12-19-race-engineer-design.md)。

## 快速开始

```powershell
# 1. 编译发布（需要 .NET 10 SDK）
dotnet publish src/RaceEngineer.App -c Release -o publish/app
dotnet publish src/RaceEngineer.Cli -c Release -o publish/app

# 2.（可选）设置 AI key；不设就只用规则模板
publish\app\re.exe set-key <Vercel AI Gateway key>
publish\app\re.exe test-ai          # 看 AI 的回复和延迟

# 3. 运行托盘程序
publish\app\RaceEngineer.exe
```

首次运行会弹出设置说明；如果还没有中文语音模型，会询问是否下载（约 150 MB，只用 CPU）。

### FM8 设置

设置 → 游戏玩法和 HUD → UDP 竞赛遥测：

- 数据输出：开
- IP 地址：`127.0.0.1`，端口：`5300`（与配置 `UdpPort` 一致）

游戏要用**无边框窗口**模式，独占全屏会盖住浮层。

### 热键与托盘

| 操作 | 默认 |
|---|---|
| 显示/隐藏浮层和 HUD（临时，不改托盘设置） | `Ctrl+Shift+F9` |
| 浮层可操作（拖动位置、删除个人最佳），再按一次回到点击穿透 | `Ctrl+Shift+F10` |

托盘菜单：语音播报开关、浮层开关、设置 AI key、打开配置文件、重新加载配置、打开数据文件夹、退出。

### 浮层怎么看

左侧色条和差值用计时屏的颜色：**紫色** = 新个人最佳，**绿色** = 比参考快，**琥珀色** = 比参考慢。
下面依次是丢时间最多的三个弯（早刹/晚刹多少米、弯速差、给油早晚）、最近一条工程师建议、
油量剩余圈数、四轮胎温（数字）和胎面剩余（细条）。

### 仪表 HUD

屏幕下方居中的一条实时仪表（托盘菜单"仪表 HUD"开关，可操作模式下可拖动）：

- **G 值圆盘**（左）：点表示身体感受到的力——刹车往上、右弯往左，拖尾约 1.2 秒淡出；内圈 1 G，外圈 2 G。
- **换挡灯 + 输入曲线**（中）：顶部一排由矮到高的分段灯条随转速点亮，由绿到琥珀到红；
  到换挡点（`Hud.ShiftAt`，默认转速表上限的 93%，FM8 的断油约在 95%）且踩着油门时整条闪蓝。
  下方是最近 6 秒的油门（绿）、刹车（红）、方向（白，中线 = 回正），旁边两根竖条是当前油门/刹车，右侧是挡位、车速和转速。
- **胎温 + 悬挂**（右）：俯视车身和四轮，胎温按颜色分段（蓝 < 65 °C < 绿 < 105 °C < 琥珀 < 120 °C < 红）；
  每个轮胎外侧的竖条是减震压缩量，接近行程尽头变琥珀，压到底变红。

## 不开游戏也能测试

```powershell
re.exe simulate --laps 6 --speed 4     # 往 UDP 5300 发一段合成赛道的数据，托盘程序会照常分析播报
```

## 用真实录像调阈值（第一个里程碑）

托盘程序默认会把每次会话的原始 UDP 包录到 `%LOCALAPPDATA%\RaceEngineer\recordings`
（保留 30 天、最多 5 GB；配置 `AutoRecord` 可关）。也可以单独录：

```powershell
re.exe record                           # Ctrl+C 结束
re.exe replay <文件.rerc>               # 列出每一圈
re.exe replay <文件.rerc> --coach       # 跑完整分析：每圈的逐弯表 + 教练会说什么
re.exe replay <文件.rerc> --coach --ai --tts   # 用 AI、真实播报，按实时速度
```

`replay --coach` 默认用临时数据库，不会改动你的个人最佳；加 `--db` 用真实数据库。
弯道识别和对比的阈值在配置文件的 `Analysis` 节，播报时机在 `Scheduler` 节。

## 配置

`%LOCALAPPDATA%\RaceEngineer\config.json`，改完在托盘点"重新加载配置"。主要项：

| 项 | 说明 |
|---|---|
| `UdpPort` | 默认 5300 |
| `Hud` | `Enabled`、`Left`/`Top`（`null` = 自动居中）、`Scale`、`Opacity`、`ShiftAt`、`TraceSeconds`、`TyreCold`/`TyreHot` |
| `ForwardTo` | 例如 `"127.0.0.1:5301"`，把原始包原样转发给 SimHub 等；`null` = 关 |
| `Ai.Model` | 默认 `anthropic/claude-haiku-5.5`（经 Vercel AI Gateway），可换任何 Gateway 模型 |
| `Ai.TimeoutSeconds` | 默认 4，超时改用规则模板 |
| `Speech.Engine` | `kokoro`（默认）或 `windows`（系统自带语音，更省内存） |
| `Speech.KokoroSpeakerId` | 3–57 中文女声，58–102 中文男声，默认 58 |
| `Speech.Volume` / `Speech.Speed` | 音量 0–1 / 语速 |
| `Speech.KokoroUnloadAfterSeconds` | 闲置多少秒后卸载语音模型以省内存，默认 30；0 = 常驻 |
| `Strategy.FuelLapsWarning` | 油量剩余少于几圈时提醒，默认 2 |
| `Strategy.TireWearWarnings` | 胎耗提醒档位，默认 0.7 / 0.85 |
| `Overlay.*` | 位置、背景不透明度、缩放、热键 |

AI key 用 Windows DPAPI 加密存在配置里，只有当前 Windows 用户能解开；环境变量 `AI_GATEWAY_API_KEY` 优先。

## 数据位置

`%LOCALAPPDATA%\RaceEngineer\`：`config.json`、`race-engineer.db`（个人最佳 + 弯道表）、`recordings\`、`logs\`、`models\`。

## 工作方式（简述）

- **定位只靠坐标**：新圈的每个点投影到参考圈轨迹上对齐，不看方向盘（手柄输入太抖）。
- **弯道识别**：参考圈上"刹车区（或松油）+ 随后的速度低谷"算一个弯，T1、T2… 按"车+赛道+等级/PI"固定存储，之后用坐标匹配。
- **有效圈**：FM8 不告诉程序圈是否无效，所以用启发式（倒带、暂停、位置跳变、距离不对的圈都不计）。正式比赛静止起步的第一圈会播报，但不做参考圈。
- **教练**：AI 只拿到得失最大的几个弯的数字；回复会被检查：只能提到数据里有的弯和数字、不超过 60 字。不合格、超时或断网就用规则模板。
- **播报时机**：只在直道开口（油门全开、没踩刹车、车速不降，且离下一个刹车点足够远，按语音实际长度算）。每圈最多一次教练播报，警告优先，过时的丢弃。

## 开发

```powershell
dotnet test        # 单元测试 + 合成赛道端到端测试
```

项目：`Core`（与游戏无关：圈、分析、教练、调度、策略、存储）、`Forza`（FM8 解析/数据源）、
`Speech`（Kokoro / Windows 语音）、`App`（托盘 + 浮层）、`Cli`（`re.exe`）。
以后接 AC EVO / ACC 只需新增一个 `IDataSource` 适配器。
