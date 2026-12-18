# Modbus 交互全过程详解

> 上一份材料讲 "帧长什么样"，这一份讲 "一次对话怎么发生、怎么结束、哪一步会出问题"。
> 图例：
>
> `assets/w1b_fig1_事务阶段.png`
>
> 、
>
> `w1b_fig2_三种结局.png`
>
> 、
>
> `w1b_fig3_多从站仲裁.png`



***

## 0. 一句话概括交互模型

**主站发一帧，从站回一帧；没有会话、没有通知、没有流控、没有并发。**

一帧请求 + 一帧应答 = 一次事务（Transaction）。事务之间严格串行。

理解了这句话，剩下所有细节都是它的推论：



* 没有通知 → 报警只能靠轮询发现，延迟 = 你的采集周期。

* 没有会话 → 每次请求都要带全上下文（地址、数量），没有 "上次那个"。

* 没有流控 → 请求发太快会把从站打懵（异常码 06），节奏必须自己控。

* 没有并发 → 一条连接上两个线程同时发 = 灾难。



***

## 1. 同一次交互，三层视角



| 视角   | 你看到的                   | 出问题时的表现         |
| ---- | ---------------------- | --------------- |
| 业务视角 | "读 10 个寄存器，拿到温度 25.3℃" | 数值不对 / 不刷新      |
| 协议视角 | 12 字节请求，9 字节响应，TID 配对  | 异常码 / 超时 / 数据错位 |
| 物理视角 | TCP 段 / 485 差分电平       | 偶发丢包、CRC 错、时好时坏 |

调试的顺序永远是**从物理到业务**：先确认报文对不对，再谈数值。



***

## 2. TCP 下的一次完整事务（六个阶段）



![事务阶段](assets/w1b_fig1_事务阶段.png)

### 阶段 ① 组帧（微秒级）



```
TID = ++_tid;                       // 自增，用来配对
MBAP: [TID_H TID_L][00 00][Len_H Len_L][UnitID]
PDU : [FC][起始地址 H L][数量 H L]
```

三个容易错的点：



* `Length` 是**其后字节数**，不是整帧长度。请求读 1 个寄存器时 Length = 6（UnitID 1 + FC 1 + 地址 2 + 数量 2）。

* `Unit ID` 直连时填 1 就行，网关后面才有意义（见第 7 节）。

* 地址要**先减基址**再填（手册 40001 → 报文 0x0000）。

### 阶段 ② 发送 + 网络传输（0.2\~2 ms）

`TcpClient.NoDelay = true` 必须开。否则小包会被 Nagle 算法攒着，40 ms 才发出去 —— 这是 "局域网却慢得离谱" 的经典原因。

### 阶段 ③ 从站处理（5\~20 ms，最容易被误判）

**这一段不是网络慢，是 PLC 慢。**

PLC 的 CPU 是按扫描周期跑的：读输入 → 执行程序 → 写输出 → 处理通信。你的请求到了网卡，要**等这一轮扫描结束、通信任务被调度**才会被处理。扫描周期 10 ms 的 PLC，响应延迟就是 0\~10 ms 随机分布。

所以：



* 不要用 "ping 通得很快" 来判断 Modbus 会不会快。

* 不要把超时设成 5 ms，那样 50% 的请求都会 "超时"。

* 想快就减小 PLC 的扫描周期，或者把通信任务优先级调高（在 PLC 侧配置，不是上位机能解决的）。

### 阶段 ④ 等待响应（必须有超时）

超时值要满足：

$\text{PLC 处理时间} + \text{网络往返} < \text{超时} < \text{采集周期}$

例：PLC 扫描 10 ms，网络 2 ms → 超时取 200\~300 ms 很宽松；采集周期 100 ms 就不能超过 100 ms（否则一个慢响应会挤掉下一拍）。

### 阶段 ⑤ 响应到达

响应必须**先读 7 字节 MBAP 头，再按 Length 读剩余**。一次 `Read` 拿到几个字节是不确定的 —— 这是 TCP 流的本质，不是设备的问题。



```
var head = new byte[7];
await ReadExactAsync(head, ct);          // 循环读到凑满为止
int len = (head[4] << 8) | head[5];
var body = new byte[len - 1];            // 减去 UnitID（已在 head[6]）
await ReadExactAsync(body, ct);
```

### 阶段 ⑥ 校验（四道关，缺一不可）



| 校验          | 不做的后果                             |
| ----------- | --------------------------------- |
| TID 与请求一致   | 上一轮的迟到响应被当成本轮数据 → 数据整体错一轮         |
| 功能码一致       | 异常响应被当正常数据解析 → 解析出天文数字            |
| 功能码最高位      | 漏掉异常码，把 `0x83 0x02` 里的 `02` 当成字节数 |
| 字节数 = 数量 ×2 | 半包 / 错帧被当数据，越界或错位                 |



***

## 3. RTU 下的一次完整事务

RTU 没有连接，只有一条共享的差分对。交互靠**时间**划界，不靠报文边界。

### 3.1 帧的边界 = 静默时间



| 间隔              | 含义                      |
| --------------- | ----------------------- |
| 字符间隔 > 1.5 字符时间 | 从站认为帧损坏，**整帧丢弃**，不回应    |
| 帧间静默 > 3.5 字符时间 | 认为一帧结束                  |
| 波特率 > 19200     | 固定用 1.75 ms 代替 3.5 字符时间 |

所以 RTU 的 "超时" 有两层含义：**帧内超时**（等一个字节）、**帧间超时**（等整帧）。工程实现上通常只用一个总超时（从发完到收完整帧）。

### 3.2 多从站总线仲裁



![多从站仲裁](assets/w1b_fig3_多从站仲裁.png)

五条硬规则：



1. **地址不匹配就完全沉默**。所以 "地址填错" 和 "设备不存在" 在现场现象一模一样，都是超时 —— 这也是为什么要先查地址再怀疑硬件。

2. 帧内字符间隔 > 1.5 字符 → 从站丢帧；帧间 > 3.5 字符 → 才算一帧结束。

3. **广播地址 0**：所有从站执行但不回应。只能用于写（读广播没意义，因为没人回答）。

4. 一个从站慢，整条总线都慢。共享总线没有 "并发"，只有 "排队"。

5. 多从站时超时设短（100\~200 ms），让坏节点快速失败，不要拖累好节点。

### 3.3 半双工的收发切换

发完必须等**最后一个字节真正发出去**（移位寄存器空）才能切接收，否则会截掉尾部。Windows 上 `SerialPort.Write` 只是写进驱动缓冲，需要 `BaseStream.Flush()` 或主动延时 1\~2 个字符时间。

现象：偶发 CRC 错、偶发少最后两个字节。**这是 485 工程的经典故障。**



***

## 4. 一次事务的逐毫秒实录（抓包视角）



```
T+0.000  上位机 写 12 字节到 socket
T+0.001  网络到达 PLC 网卡（局域网 1 ms）
T+0.001  PLC 通信任务未就绪，请求排队
T+0.008  PLC 本轮扫描结束，通信任务取走请求
T+0.008  PLC 解析：FC03、地址 100、数量 2 → 合法
T+0.009  PLC 组响应 9 字节并发出
T+0.010  上位机收到前 7 字节（MBAP 头）
T+0.010  上位机读到 Length=7，继续读 6 字节
T+0.010  校验 TID ✓ 功能码 ✓ 字节数 ✓ → 得到 100、200
─────────────────────────────────────────────
总 RTT = 10 ms，其中 8 ms 是 PLC 的处理延迟
```

看懂这张表的意义：**当客户说 "通信慢" 时，你要能立刻分出是网络慢还是 PLC 慢。** 方法就是把这两个数字分别测出来（连续 ping + 连续读的 RTT 分布对比）。



***

## 5. 一次请求的三种结局（加第四种）



![三种结局](assets/w1b_fig2_三种结局.png)

### 5.1 正常响应

功能码回显，带字节数 + 数据。

### 5.2 异常响应（链路是好的！）



```
请求：... 01 03 00 00 00 02
异常：... 01 83 02            ← FC|0x80, 异常码 02（非法数据地址）
```

**关键认知：异常响应证明通信链路完全正常**，设备收到了、解析了、并且礼貌地告诉你 "你这个地址不对"。

要做的不是重连，而是**修正请求内容**：



| 异常码      | 先查什么                            |
| -------- | ------------------------------- |
| 01 非法功能  | 该设备不支持这个功能码（比如只支持 03 不支持 04）    |
| 02 非法地址  | **地址基址算错**（最常见的 1 基 / 0 基）、数量越界 |
| 03 非法数据值 | 数量超限（>125 寄存器）、写值越界             |
| 04 从站故障  | PLC 程序错误、模块掉线、DB 未定义            |
| 06 从站忙   | 请求太密，**降频**或加大间隔                |

### 5.3 超时（链路 / 设备问题）

200 ms 内一个字节都没收到。原因谱系：地址错、设备断电、网关不通、网线断、IP 冲突、端口不对。

### 5.4 第四种：收到了但是脏的

收到了字节，但 TID 不匹配 / CRC 错 / 长度不符 / 功能码对不上。

处理原则：**丢弃并重发**，不要试图 "尽力解析"。脏帧强行解析出来的数值，比没数据更危险（可能触发错误的工艺动作）。

### 5.5 排查第一分叉点



```
收到响应了吗？
├─ 收到了，是异常码 → 链路好，改请求（地址/数量/功能码）
├─ 收到了，但校验不过 → 干扰/半包处理错/超时后缓冲未清空
└─ 没收到 → 链路问题（先 ping、再抓包、最后查地址）
```

这一个分叉能省掉现场 70% 的排查时间。



***

## 6. 事务配对与并发

### 6.1 TID 到底干嘛用的



```
事务 A：TID=1 发出 → 迟到 → 80 ms 后回来
事务 B：TID=2 发出 → 40 ms 后回来
如果不校验 TID：B 收到的是 A 的数据 → 数据整体错一轮，且很难复现
```

规范上 Modbus TCP 允许多个未完成事务共存（靠 TID 区分），但**绝大多数 PLC 的 Modbus Server 是串行处理的**，并发只会制造队头阻塞和超时。所以工程上一律串行。

### 6.2 超时后必须清空缓冲区

这是最容易漏的一条。超时后如果不清空，下一个事务会先读到上一轮的迟到响应：



```
事务 A 超时 → 缓冲区里还留着 A 的响应
事务 B 发出 → 先读到 A 的响应 → TID 不匹配 → 报"帧错误"
→ 然后 B 的真实响应又变成下一轮的脏数据 → 连锁错乱
```

处理方式：**每次事务开始前丢弃接收缓冲里的残留（或用 "读到 TID 匹配为止，最多丢弃 N 帧"）**。

### 6.3 事务队列

一个设备一条串行队列，业务层随便并发调用，底层排队执行：



```
public sealed class DeviceChannel
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> op,
                                         TimeSpan timeout, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeout);
            return await op(cts.Token);
        }
        finally { _gate.Release(); }
    }
}
```

队头阻塞是必然的（一个慢请求会挡住后面所有请求），所以**优先级高的点位要和慢点位分设备 / 分通道**，不要放在一条队列里。



***

## 7. 网关场景：Unit ID 的真正用途

典型现场：



```
上位机 ──TCP:502──> 串口服务器/网关(192.168.1.50) ──RS485──> 从站 1、2、3
```

交互过程变成：



1. 上位机发 Modbus TCP 帧，`Unit ID = 3`。

2. 网关剥掉 MBAP，把 Unit ID 当作 485 从站地址，加 CRC 组装成 RTU 帧发出。

3. 485 上 3 号从站响应。

4. 网关把 RTU 响应转回 TCP 帧，回给上位机（TID 原样带回）。

所以：**Unit ID 就是网关后面那台从站的地址。** 直连设备时它没意义，填 1 即可。

### 7.1 超时链（配错了会出 "幽灵")



```
上位机超时  >  网关超时  >  从站响应时间
   500 ms        300 ms        50 ms
```

如果反了（上位机 300 ms、网关 500 ms）：上位机已经超时放弃了，网关还在等；等从站响应回来，网关回一个 "迟到响应"，上位机此时已经在发下一个事务 → TID 不匹配 → 数据全乱。

### 7.2 网关特有的异常



| 异常码  | 含义                  |
| ---- | ------------------- |
| 0x0A | 网关路径不可用（网关自己出了问题）   |
| 0x0B | 网关目标设备无响应（后面那台从站没回） |

看到 0x0B 就别再查上位机了，直接去查 485 那段。



***

## 8. 交互阶段 ↔ 状态机的映射

上一份材料的状态机，其实就是把 "每次事务的结局" 累积成链路状态：



| 事务结果    | 状态影响                              |
| ------- | --------------------------------- |
| 正常响应    | 连续失败清零 → Online                   |
| 异常响应    | **不算链路失败**（链路好的），只记业务错误           |
| 超时 / 断链 | 连续失败 +1 → 到阈值转 Degraded / Faulted |
| 脏帧      | 连续失败 +1，并单独记 "帧错误" 计数             |

这个区分非常重要：如果你的代码把 "异常响应" 也当成链路故障，结果就是 ——**点位配错了一个地址，整个链路被判定为断开并疯狂重连**。现场表现是 "一上电就报通信故障"，实际是配置问题。



***

## 9. 完整代码：一次事务的全流程



```
public sealed record ModbusResult(ushort[] Values, string? ExceptionCode);

public sealed class ModbusTcpChannel : IDisposable
{
    private TcpClient? _tcp;
    private NetworkStream? _ns;
    private ushort _tid;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly byte[] _drain = new byte[512];

    public async Task ConnectAsync(string host, int port = 502, CancellationToken ct = default)
    {
        _tcp = new TcpClient { NoDelay = true };
        await _tcp.ConnectAsync(host, port, ct);
        _ns = _tcp.GetStream();
    }

    /// <summary>一次完整事务：组帧 → 发送 → 收 → 四道校验 → 解包</summary>
    public async Task<ModbusResult> ReadHoldingAsync(byte unitId, ushort start, ushort count,
                                                     TimeSpan timeout, CancellationToken ct)
    {
        if (count is 0 or > 125) throw new ArgumentOutOfRangeException(nameof(count));

        await _gate.WaitAsync(ct);
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeout);

            // ---- ① 组帧 ----
            ushort tid = unchecked(++_tid);
            var req = new byte[12];
            req[0] = (byte)(tid >> 8); req[1] = (byte)tid;
            req[4] = 0x00; req[5] = 0x06;                 // Length = 6
            req[6] = unitId;
            req[7] = 0x03;
            req[8] = (byte)(start >> 8); req[9] = (byte)start;
            req[10] = (byte)(count >> 8); req[11] = (byte)count;

            // ---- 超时后清残留，避免上一轮迟到响应污染本轮 ----
            await DrainAsync(cts.Token);

            // ---- ② 发送 ----
            await _ns!.WriteAsync(req, cts.Token);

            // ---- ③④ 读 MBAP 头 + 按 Length 读剩余 ----
            var head = new byte[7];
            await ReadExactAsync(head, cts.Token);
            int len = (head[4] << 8) | head[5];
            if (len is < 2 or > 260) throw new IOException($"MBAP Length 非法：{len}");
            var body = new byte[len - 1];
            await ReadExactAsync(body, cts.Token);

            // ---- ⑥ 校验 ----
            int respTid = (head[0] << 8) | head[1];
            if (respTid != tid)
                throw new IOException($"TID 不匹配：期望 {tid}，收到 {respTid}（可能是上一轮的迟到响应）");

            byte fc = body[0];
            if ((fc & 0x80) != 0)                          // 异常响应：链路是好的
                return new ModbusResult(Array.Empty<ushort>(),
                                        $"0x{body[1]:X2}{Describe(body[1])}");
            if (fc != 0x03) throw new IOException($"功能码不符：0x{fc:X2}");

            int bc = body[1];
            if (bc != count * 2) throw new IOException($"字节数不符：期望 {count * 2}，收到 {bc}");

            var values = new ushort[count];
            for (int i = 0; i < count; i++)
                values[i] = (ushort)((body[2 + i * 2] << 8) | body[3 + i * 2]);
            return new ModbusResult(values, null);
        }
        finally { _gate.Release(); }
    }

    private static string Describe(byte code) => code switch
    {
        0x01 => " 非法功能", 0x02 => " 非法地址（先查 1 基/0 基）",
        0x03 => " 非法数据值（查数量上限）", 0x04 => " 从站故障",
        0x06 => " 从站忙（降频）", 0x0A => " 网关路径不可用",
        0x0B => " 网关目标无响应（去查 485）", _ => " 未知异常"
    };

    /// <summary>把缓冲区里的残留读掉（非阻塞）</summary>
    private async Task DrainAsync(CancellationToken ct)
    {
        while (_ns!.DataAvailable)
        {
            int n = await _ns.ReadAsync(_drain, ct);
            if (n <= 0) break;
        }
    }

    private async Task ReadExactAsync(byte[] buf, CancellationToken ct)
    {
        int off = 0;
        while (off < buf.Length)
        {
            int n = await _ns!.ReadAsync(buf.AsMemory(off), ct);
            if (n == 0) throw new IOException("对端关闭了连接");
            off += n;
        }
    }

    public void Dispose() { _ns?.Dispose(); _tcp?.Dispose(); _gate.Dispose(); }
}
```

这段代码里有 4 个 "现场才会懂" 的细节：`NoDelay`、`DrainAsync`、`ReadExactAsync`、`TID 校验`。面试时讲这四个，比背 20 个功能码有用。



***

## 10. 交互异常对照表（拿着抓包对号入座）



| Wireshark 里看到什么        | 根因                 | 处理               |
| ---------------------- | ------------------ | ---------------- |
| 请求发出，无响应，30 s 后 TCP 重传 | 对端不在 / 网络断         | ping、查交换机、查 IP   |
| 有响应但 TID 是上一轮的         | 超时后没清缓冲            | 加 Drain          |
| 响应 Length 比预期短         | 只读了部分字节            | ReadExact 循环读    |
| 响应 `83 02`             | 地址算错               | 查 1 基 / 0 基      |
| 响应 `83 03`             | 数量超限（>125）         | 分块读              |
| 响应 `83 06`             | 请求太密               | 降频、加间隔           |
| 响应 `8B`                | 网关后面的从站没回          | 查 485 段          |
| 每 40 ms 才发一帧           | Nagle 算法在攒包        | `NoDelay = true` |
| RTT 稳定 20\~50 ms       | PLC 扫描周期长          | 不是网络问题，调 PLC     |
| 偶发 CRC 错（RTU）          | 485 切换太早 / 干扰      | 加发送后延时、单端接地      |
| 一小时后开始超时               | 连接泄漏 / Session 没释放 | 连接池、定期重建         |



***

## 11. 自测（能答对 6 题就算过关）

**Q1** 请求已经超时了，但抓包显示设备 50 ms 后回了响应。你的程序下一轮会发生什么？

**Q2** 一次事务里，哪一段最可能长达 20 ms？为什么 ping 测不出来？

**Q3** 收到 `01 83 02` 说明什么？下一步做什么？

**Q4** 一条连接上两个线程同时读，为什么必须禁止？

**Q5** 485 总线上 5 个从站，1 个坏了，怎么把影响降到最小？

**Q6** 网关后面 Unit ID 填错了会怎样？

**Q7** 为什么 "异常响应" 不能算链路故障？

**Q8** 采集周期 100 ms、超时设 200 ms，会有什么问题？



***

## 12. 回到上一份材料的验收清单

这三点能答上来，说明交互过程真的通了：



* [ ] 能画出一次事务的六阶段，并说出每阶段量级

* [ ] 能解释 "异常响应 ≠ 超时"，并说出各自该查什么

* [ ] 能说清 TID 的作用，以及不用它会出什么事故