# 控制卡适配器 API 对照表

配套代码：`Cards/`（适配器）、`Vendor/`（厂商 API 影子层）。
配套文档：《运动控制卡开发详解》§2 选型、§10 C# 封装架构。

这份表的用途不是背函数名，而是让你在**同一个 Demo 里切换四种卡**时，一眼看出"同样一件事，四家分别怎么做"。
真正值钱的是第 3 节那张"世界观差异"表 —— 面试和现场踩的坑都长在那里。

---

## 1. 四层结构（为什么要有影子层）

```
Abstractions/     IAxis · IMotionCard · AxisCapabilities · MotionUnits      ← 零厂商依赖
Cards/            LeadshineDmcCard / GoogolGtsCard / ZmotionCard (+各自的 Axis)  ← 只做"语义翻译"
Vendor/           I<厂商>Api + <厂商>ShadowApi(纯 C#) + 将来 RealApi(DllImport)
                  ├── Leadshine/  dmc_ 系列
                  ├── Googol/     GT_ 系列 + GtsStatusBits（32 位状态字）
                  └── Zmotion/    ZAux_ 系列 + ZmcStatusBits
Simulator/        MotionGroup · TProfile · ServoModel                       ← 物理引擎
Runtime/          MotionService · SelfTest · (将来的 AxisStatusPoller)
```

- **适配器**只依赖 `ILeadshineApi` 这种"影子接口"，它的方法名就是手册里的函数名。
- **影子层**（`LeadshineShadowApi`）把每次调用打到 `VendorApiLog`，背后用 `SimulatedCard` 当物理引擎。
  于是同一份适配器代码：接影子 = 无硬件可跑可看日志；接 `DllImport` 实现 = 直接驱动真卡，适配器零改动。
- 换卡在 `MotionCardFactory.Create(kind)` 里，全项目只有这一处 `switch`。业务代码、界面都不许出现厂商判断。

---

## 2. 成员级映射

### 2.1 卡级（IMotionCard）

| 抽象成员 | 仿真卡 | 雷赛 DMC（`dmc_`） | 固高 GTS（`GT_`/`GTN_`） | 正运动 ZMC（`ZAux_`） |
|---|---|---|---|---|
| `StartEngine` | 起 1 ms 引擎线程 | `dmc_board_init` + `dmc_set_equiv` + 起状态轮询 | `GT_Open` + `GT_LoadConfig` + `GT_ClrSts` | `ZAux_OpenEth` + 各轴参数初始化 |
| `StopEngine` | 停线程 | `dmc_board_close` | `GT_Close` | `ZAux_Close` |
| `Line2D` | 自己规划后入 FIFO | `dmc_set_vector_profile_unit` + `dmc_line_unit` | `GT_LnXY`（缓存区指令，写进去就走，不用 Update） | `ZAux_Direct_MoveAbs`（内部 `BASE(a,b)` + `MOVEABS(x,y)`） |
| `Arc2D` | 弦高离散成小线段 | 同左（或 `dmc_arc_move_unit` 硬件圆弧） | `GT_ArcXYC`（**硬件圆弧**，圆心由终点+半径+方向反推） | 同左离散（硬件版是 BASIC 的 `MOVECIRC`） |
| `GroupFifoFree` | 自己算（精确） | 连续插补缓冲余量（型号相关，需自己数） | **`GT_CrdSpace`**（只报剩余；深度 32 或 1024） | `ZAux_Direct_GetRemain_LineBuffer`（= BASIC `REMAIN`） |
| `GroupFifoCount` | 精确 | 同上 | **深度 − 剩余**（固高不报已用） | 同上 |
| `ClearGroupFifo` | 清队列 | `dmc_conti_close_list` | `GT_BufClear`（运动中慎用） | 逐轴 `ZAux_Direct_Single_Cancel(imode=2)` |
| `SetFifoCapacity` | 可以随便改 | **改不了**（型号固定） | **改不了**（型号/固件定） | **改不了**（控制器固件定） |
| `StopAll` | 组级 Stop | 逐轴 `dmc_stop` | `GT_Stop(axisMask, option)`（一次停多轴） | `ZAux_Direct_Rapidstop`（急停）/ 逐轴 `Cancel` |
| `ResetAlarms` | 清仿真标志 | `dmc_clr_alarm`（+ 驱动器报警复位） | **`GT_ClrSts`** | 要在控制器里发 BASIC（`ALMCLR` 类，随固件） |

### 2.2 轴级（IAxis）

| 抽象成员 | 仿真卡 | 雷赛 DMC | 固高 GTS | 正运动 ZMC |
|---|---|---|---|---|
| `ServoEnable` | 直接改标志 | `dmc_write_outbit`（SON 信号） | `GT_AxisOn` / `GT_AxisOff` | `ZAux_Direct_SetAxisEnable`（`AXIS_ENABLE`） |
| `MoveAbsolute` | 入 FIFO 排队 | `dmc_set_profile_unit` + `dmc_pmove_unit` | `GT_PrfTrap`+`SetTrapPrm`+`SetVel`+`SetPos`+**`GT_Update`** | `SetSpeed/SetAccel/SetDecel` + `Single_MoveAbs`（无需 Update） |
| `MoveVelocity` | 速度模式 | `dmc_vmove_unit` | `GT_PrfJog` + `GT_SetJogPrm` + `GT_SetVel` + `GT_Update` | `Single_Vmove(dir)` |
| `Stop` | 清当前段 | `dmc_stop(mode)` 0=减速 1=急停 | `GT_Stop(mask, option)` 0=平滑 1=急停 | `Single_Cancel(imode)` 0/1/2/3 四种模式 |
| `SetPosition` | 改指令位置 | `dmc_set_position_unit` | `GT_SetPrfPos` | `ZAux_Direct_SetDpos`（`DPOS(轴)=值`） |
| `CommandPos` | 字段 | `dmc_get_position_unit` | `GT_GetPrfPos` | `ZAux_Direct_GetDpos` |
| `ActualPos` | 伺服模型 | `dmc_get_encoder_position_unit` | `GT_GetEncPos` | `ZAux_Direct_GetMpos` |
| `FollowingError` | 指令−实际 | 两个位置相减 | **`GT_GetAxisError`**（直接给） | 两个位置相减（也有 `FE` 参数） |
| `PlanDone` | 队列空 | `dmc_check_done` | 状态字 **bit10 规划运动** 取反 | `ZAux_Direct_GetIfIdle`（`IDLE`） |
| `InPosition` | PlanDone + 误差窗口 | 同左（窗口要自己判） | 状态字 **bit11 电机到位**（误差带 + 保持时间） | IDLE + 误差窗口（或看 `INP` 信号） |
| `State` | 四态枚举 | 报警位 + 使能 + done 组合 | 状态字按位解 | `AXISSTATUS` 按位解 + `AXIS_ENABLE` |
| 软限位 | 适配器拦 | `dmc_set_softlimit`（卡兜住） | `GT_SetSoftLimit`（脉冲） | `ZAux_Direct_SetFsLimit/SetRsLimit`（unit） |

---

## 3. 世界观差异（这张才是重点）

| 维度 | 仿真卡（本项目） | 雷赛 DMC | 固高 GTS/GTN | 正运动 ZMC |
|---|---|---|---|---|
| 组织单位 | 一个插补组 | 轴 + **坐标系 crd**（DMC3000 支持 2 个，每坐标系 2\~8 轴直线、2 轴圆弧） | 轴 + 核心 core + 坐标系 crd | 全局轴号，**没有坐标系概念** |
| 参数何时生效 | 入队即生效 | 设 profile 后命令即刻生效 | 设参数只是写寄存器，**必须 `GT_Update`** | 写轴参数后发运动即可 |
| 加减速参数 | 加速度 mm/s² | **时间 tAcc（秒）**，t = v / a | **加速度 脉冲/ms²**（注意 ms！） | 加速度 units/s² |
| 缓冲 | 软件队列，深度可配 | 卡内连续插补缓冲，深度固定 | PT FIFO，32 或 1024 段可选 | 控制器内缓冲 |
| 状态读取 | 属性直读 | 单点查询函数 | **一个 32 位状态字** GT_GetSts | 轴状态 + 扩展状态 |
| 接口形态 | C# 对象 | 纯函数调用（DllImport） | 纯函数调用 | **本质是发 BASIC 命令字符串** |
| 连接 | 进程内 | PCIe 卡 + 驱动 | PCIe 或网口 | 以太网（`192.168.0.11` 是默认地址） |
| 多卡 | — | 卡号 0..n | 核心/资源号 | 句柄 |

三条最容易翻车的推论：

1. **单位不是只有脉冲当量。** 固高加速度单位是 脉冲/**ms²**，从 mm/s² 换算要乘脉冲当量再除 1e6；
   雷赛给的是"加减速时间"，得先 t = Δv / a。只换脉冲当量不换时间基准，速度会差 1000 倍或完全不对。
2. **"设了参数"≠"开始动"。** 固高少一句 `GT_Update`，程序完全正常、电机就是不动 —— 这是固高第一大坑。
3. **"卡内缓冲"和"上位机缓冲"是两种东西。** 仿真卡是你自己排的队列，所以你要算前瞻；
   雷赛/固高的缓冲在卡里，前瞻是卡做的，你只要"喂段 + 查空位"。把两者混为一谈，就会出现
   "我在上位机做了前瞻，结果卡又规划了一遍"这种双重规划。

---

## 4. 同一动作，四种写法

```csharp
// ① 本项目抽象（业务层只写这一行，四种卡都不变）
card.Line2D(new[]{0,1}, 100, 0, vel: 100, acc: 500, dec: 500);

// ② 雷赛：注意 tAcc = 100/500 = 0.2 s，给的是时间不是加速度
dmc_set_vector_profile_unit(0, 0, 0, 100, 0.2, 0.2, 0);
dmc_line_unit(0, 0, 2, new ushort[]{0,1}, new double[]{100, 0}, 1);

// ③ 固高：插补命令自带触发；点位才需要 Update
GT_LnXY(crd: 0, x: 100, y: 0, synVel: 100, synAcc: 1, velEnd: 0, option: 0);
// 点位写法：GT_PrfTrap → GT_SetTrapPrm{acc=1 脉冲/ms²} → GT_SetPos → GT_Update

// ④ 正运动：先写轴参数，再发运动（也可以直接发 BASIC 字符串）
ZAux_Direct_SetSpeed(h, 0, 100f);
ZAux_Direct_SetAccel(h, 0, 5f);
ZAux_Direct_Single_MoveAbs(h, 0, 100f);
```

---

## 5. 接下一家卡的 6 个动作（照这个顺序做，不会返工）

1. **影子接口**：在 `Vendor/<厂商>/` 新建 `I<厂商>Api.cs`，方法名照手册抄，参数顺序别自作聪明改。
2. **影子实现**：建 `XxxShadowApi`，背后挂一个 `SimulatedCard` 当物理引擎，每次调用写 `VendorApiLog`。
   到这一步就能**不开硬件**把调用序列跑出来，先验证"语义翻译对不对"。
3. **适配器**：复制 `LeadshineDmcCard` + `LeadshineDmcAxis` 改名，把 `dmc_*` 换成该厂函数。
   三个换算必须在这里做完：单位、时间基准、起点（圆弧离散要自己缓存规划末端）。
4. **工厂开关**：在 `MotionCardFactory` 加一行。业务层零改动 —— 这就是分层的验收标准。
5. **自检**：在 `SelfTest` 加一组，断言"跑完一圈 + 耗时接近理论 + 日志里出现了该厂函数"。
6. **接真机**：写 `XxxRealApi`，**DllImport 全部集中在这一个文件**，然后把工厂里 `new XxxShadowApi()` 换掉。

做完三家之后补两条经验（清单里最容易漏的）：

- **"寄存器型"厂商（固高）的影子层必须真的延迟提交。** 不能 `SetPos` 就直接改物理引擎的目标 ——
  要先把参数写进 `_pending[]` 假装写寄存器，等 `Update` 才提交。否则你在影子层里永远遇不到
  "忘了 Update、电机不动"这个真机上最常见的坑。
- **"命令字符串型"厂商（正运动）的影子层要把拼出来的字符串打出来。** 只打
  `ZAux_Direct_MoveAbs(...)` 的话，你永远不知道它其实是 `BASE(0,1)：MOVEABS(x,y)`；
  用 `⟨…⟩` 附在日志后面，才能建立 "ZAux 调用 ↔ BASIC 命令" 的直觉。

红线三条（《运动控制卡开发详解》§10.2）：DllImport 只在一个文件、short 错误码在边界转异常、
一张卡的所有 API 调用必须串行（`SemaphoreSlim(1,1)` 或专用单线程队列）。

---

## 6. 当前状态

三家**全部实现**，都接影子层，无硬件可跑。`--selftest` 的第 6/7/8 组分别验证它们跑同一圈：

| 卡 | 适配器 | 影子层 | 跑完一圈 | 一条插补的原貌 |
|---|---|---|---|---|
| 仿真卡 | `Simulator/SimulatedCard` | — | 2.80 s | 物理引擎本体 |
| 雷赛 DMC | `Cards/LeadshineDmcCard` + `Axis` | ✅ `LeadshineShadowApi` | 2.80 s | `dmc_line_unit(0,0,2,[0,1],[39.92,2.51],1)` |
| 固高 GTS | `Cards/GoogolGtsCard` + `Axis` | ✅ `GoogolShadowApi` | 2.81 s | `GT_LnXY(0,523253,32920,1310.72,6.554,0,0)` |
| 正运动 ZMC | `Cards/ZmotionCard` + `Axis` | ✅ `ZmotionShadowApi` | 2.82 s | `ZAux_Direct_MoveAbs(h,2,[0,1],[39.921,2.512]) ⟨BASE(0,1)：MOVEABS(39.921,2.512)⟩` |

（理论值 2.71 s。三张卡差 0.01 s，说明差异全在"怎么翻译"，不在"能不能跑"。）

### 三家影子层各教会你一件事

| 影子层 | 它是怎么模拟的 | 你能亲手验证的那件事 |
|---|---|---|
| `LeadshineShadowApi` | 参数照搬 dmc_，单位 unit | **加速度被翻译成加减速时间**：日志里 `dmc_set_vector_profile_unit(…,0.2,0.2,0)` 的 0.2 就是从 100/500 算出来的 |
| `GoogolShadowApi` | 内部维护一张"寄存器表"（`_pending`），只有 `GT_Update` 才提交给物理引擎 | **必须 Update 才动**：不调它，点位指令写进去了、日志也正常、电机就是不动 |
| `ZmotionShadowApi` | 每条 ZAux 调用后面用 `⟨…⟩` 打出它拼出的 BASIC 字符串 | **ZAux 只是 BASIC 的语法糖**：`MoveAbs` → `BASE(0,1)：MOVEABS(x,y)` |

### 接真机的最后一步（三家一样）

写 `XxxRealApi`：把 `I<厂商>Api` 的每个方法写成 `DllImport`，**全部集中在这一个文件**；
然后在 `MotionCardFactory` 里把 `new XxxShadowApi()` 换成 `new XxxRealApi()`。
适配器、`MotionService`、界面、自检代码**一行都不改** —— 这就是分层架构的验收标准。

⚠ 真机验证不了的部分（脉冲频率上限、抖动、接线干扰、驱动器报警细节）只能上硬件。
影子层管不到这些，别拿它当性能依据。