# -*- coding: utf-8 -*-
"""第一周学习材料配图 v2：Modbus 报文 / 通信状态机 / 轮询时序 / 协议栈分层"""
import os
import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt
from matplotlib.patches import FancyBboxPatch, FancyArrowPatch, Rectangle

plt.rcParams["font.sans-serif"] = ["Microsoft YaHei", "SimHei"]
plt.rcParams["axes.unicode_minus"] = False

OUT = r"D:\Projects\运控学习\assets"
os.makedirs(OUT, exist_ok=True)

C_BLUE, C_RED, C_GREEN, C_ORANGE, C_GRAY = "#2C6FB5", "#C0392B", "#1E8449", "#B7791F", "#555555"


# ================= 图1：Modbus TCP 报文逐字节 =================
def draw_frame(ax, fields, title, note):
    x = 0.0
    for text, color in fields:
        ax.add_patch(Rectangle((x, 0), 1.0, 1.0, facecolor=color, edgecolor=color,
                               lw=1.4, alpha=0.20))
        ax.add_patch(Rectangle((x, 0), 1.0, 1.0, facecolor="none", edgecolor=color, lw=1.4))
        ax.text(x + 0.5, 0.5, text, ha="center", va="center", fontsize=10)
        ax.text(x + 0.5, 1.04, f"{x:.0f}", ha="center", va="bottom", fontsize=7.5, color="#999")
        x += 1.0
    ax.set_xlim(-0.2, max(x, 12.5))
    ax.set_ylim(-1.75, 1.95)
    ax.axis("off")
    ax.text(0, 1.32, title, fontsize=11.5, va="bottom", fontweight="bold", color="#2C3E50")
    ax.text(0, -0.62, note, fontsize=9.5, va="top", color="#333", linespacing=1.55)
    return x


fig, axes = plt.subplots(2, 1, figsize=(13.2, 8.0))

req = [("0x00", C_BLUE), ("0x01", C_BLUE), ("0x00", C_BLUE), ("0x00", C_BLUE),
       ("0x00", C_BLUE), ("0x06", C_BLUE), ("0x01", C_ORANGE),
       ("0x03", C_RED), ("0x00", C_GREEN), ("0x00", C_GREEN),
       ("0x00", C_GREEN), ("0x02", C_GREEN)]
draw_frame(axes[0], req,
           "① 请求帧：读从站 1 的保持寄存器，起始地址 0x0000（文档里叫 40001），读 2 个",
           "· Transaction ID 由主站自增，用来把响应和请求配对——异步、乱序、并发都能对上\n"
           "· Protocol ID 固定 0x0000；Length = 其后字节数（UnitID + PDU，共 6）\n"
           "· Unit ID 是网关后面挂的从站号；直连时通常填 1\n"
           "· 地址 0x0000 对应手册里的 40001：文档 1 基、报文 0 基，这是第一大坑")
axes[0].annotate("", xy=(0.0, -0.16), xytext=(7.0, -0.16),
                 arrowprops=dict(arrowstyle="<->", color=C_BLUE, lw=1.6))
axes[0].text(3.5, -0.36, "MBAP 报文头（7 字节）", ha="center", va="top", fontsize=9.5, color=C_BLUE)
axes[0].annotate("", xy=(7.0, -0.16), xytext=(12.0, -0.16),
                 arrowprops=dict(arrowstyle="<->", color=C_RED, lw=1.6))
axes[0].text(9.5, -0.36, "PDU（功能码 + 数据）", ha="center", va="top", fontsize=9.5, color=C_RED)

rsp = [("0x00", C_BLUE), ("0x01", C_BLUE), ("0x00", C_BLUE), ("0x00", C_BLUE),
       ("0x00", C_BLUE), ("0x07", C_BLUE), ("0x01", C_ORANGE),
       ("0x03", C_RED), ("0x04", C_GREEN),
       ("0x00", C_GREEN), ("0x64", C_GREEN), ("0x00", C_GREEN), ("0xC8", C_GREEN)]
draw_frame(axes[1], rsp,
           "② 响应帧：字节数 0x04，两个寄存器 = 0x0064(100) 和 0x00C8(200)，每个寄存器高字节在前",
           "· 出错时功能码最高位置 1（0x83），后跟 1 字节异常码：01 非法功能 / 02 非法地址 / 03 非法数据 / 04 从站故障 / 06 从站忙\n"
           "· 32 位量（int32、float）占 2 个寄存器，顺序可能是 ABCD 或 CDAB，必须查设备手册确认——这是第二大坑\n"
           "· 位读写（01/02/05/15）与字读写（03/04/06/16）是两套地址空间，别混用")

fig.suptitle("Modbus TCP 报文结构（逐字节）", fontsize=14.5, y=0.985)
fig.tight_layout(rect=[0, 0, 1, 0.955], h_pad=1.2)
fig.savefig(os.path.join(OUT, "w1_fig1_Modbus报文.png"), dpi=160)
plt.close(fig)


# ================= 图2：通信链路状态机 =================
fig, ax = plt.subplots(figsize=(13.6, 7.4))
ax.set_xlim(0, 13.6)
ax.set_ylim(0, 7.4)
ax.axis("off")


def state(cy, title, sub, fc, ec):
    x, w, h = 1.0, 4.6, 0.92
    ax.add_patch(FancyBboxPatch((x, cy - h / 2), w, h,
                                boxstyle="round,pad=0.05,rounding_size=0.16",
                                fc=fc, ec=ec, lw=1.9))
    ax.text(x + w * 0.34, cy, title, ha="center", va="center", fontsize=12,
            fontweight="bold", color=ec)
    ax.text(x + w * 0.73, cy, sub, ha="center", va="center", fontsize=8.6, color="#444")


def down_arrow(y_from, y_to, text):
    ax.add_patch(FancyArrowPatch((3.3, y_from), (3.3, y_to), arrowstyle="-|>",
                                 mutation_scale=16, lw=1.8, color="#333",
                                 shrinkA=0, shrinkB=0))
    ax.text(3.5, (y_from + y_to) / 2, text, fontsize=9.5, va="center", color="#333",
            bbox=dict(fc="white", ec="none", pad=1.5))


Y = [6.35, 4.95, 3.55, 2.15, 0.75]
state(Y[0], "Disconnected", "未连接（初始/手动断开）", "#F4F6F7", C_GRAY)
state(Y[1], "Connecting", "建链/握手/读设备信息", "#FEF9E7", C_ORANGE)
state(Y[2], "Online", "周期采集正常", "#EAFAF1", C_GREEN)
state(Y[3], "Degraded", "偶发失败，重试中", "#FEF5E7", C_ORANGE)
state(Y[4], "Faulted", "连续失败≥N/认证失败", "#FDEDEC", C_RED)

down_arrow(Y[0] - 0.46, Y[1] + 0.46, "用户启用 / 开机自检")
down_arrow(Y[1] - 0.46, Y[2] + 0.46, "建链成功")
down_arrow(Y[2] - 0.46, Y[3] + 0.46, "连续失败 1~3 次")
down_arrow(Y[3] - 0.46, Y[4] + 0.46, "连续失败 ≥ N 次")

# 恢复通道（右侧两条竖线）
ax.plot([6.8, 6.8], [Y[3], Y[2] + 0.05], color=C_GREEN, lw=1.8)
ax.plot([5.6, 6.8], [Y[2] + 0.05, Y[2] + 0.05], color=C_GREEN, lw=1.8)
ax.add_patch(FancyArrowPatch((6.8, Y[2] + 0.05), (5.6, Y[2] + 0.05), arrowstyle="-|>",
                             mutation_scale=14, lw=1.8, color=C_GREEN,
                             shrinkA=0, shrinkB=0))
ax.plot([5.6, 6.8], [Y[3], Y[3]], color=C_GREEN, lw=1.8)
ax.text(7.0, (Y[2] + Y[3]) / 2 + 0.05, "退避 1→2→4s 后重试成功", fontsize=9.5,
        color=C_GREEN, va="center", rotation=90)

ax.plot([8.6, 8.6], [Y[4], Y[1] - 0.05], color=C_RED, lw=1.8)
ax.plot([5.6, 8.6], [Y[4], Y[4]], color=C_RED, lw=1.8)
ax.plot([5.6, 8.6], [Y[1] - 0.05, Y[1] - 0.05], color=C_RED, lw=1.8)
ax.add_patch(FancyArrowPatch((8.6, Y[1] - 0.05), (5.6, Y[1] - 0.05), arrowstyle="-|>",
                             mutation_scale=14, lw=1.8, color=C_RED,
                             shrinkA=0, shrinkB=0))
ax.text(8.8, (Y[1] + Y[4]) / 2, "退避封顶 30s，到点必重试", fontsize=9.5,
        color=C_RED, va="center", rotation=90)

ax.text(9.5, 7.0,
        "设计要点\n\n"
        "1. 状态只由两个量驱动：连续失败次数、最后一次成功时间。\n"
        "   不靠 UI 点按钮，不靠 catch 里随手改标志位。\n\n"
        "2. 降级要能说清原因：超时 / 异常码 / CRC 错 / 端口被占。\n"
        "   现场最怕只看到一个红灯，没有任何信息。\n\n"
        "3. 重连必须指数退避（1→2→4→8s，封顶 30s）。\n"
        "   不退避会把交换机和 PLC 的连接数打满，反而永远连不上。\n\n"
        "4. Faulted 不是终点：仍按退避周期重试，\n"
        "   但这期间对外提供的数据必须带\"已失效\"标记，不能静默给旧值。\n\n"
        "5. 写操作单独计数：写失败不能简单重试，\n"
        "   要先回读确认上一次到底写没写进去。",
        fontsize=9.8, va="top", color="#2C3E50", linespacing=1.6)

ax.set_title("通信链路状态机（工业通信组件的骨架）", fontsize=14.5, pad=12, loc="left", x=0.02)
fig.tight_layout()
fig.savefig(os.path.join(OUT, "w1_fig2_通信状态机.png"), dpi=160)
plt.close(fig)


# ================= 图3：轮询时序 =================
fig, ax = plt.subplots(figsize=(12.6, 6.2))
ax.set_xlim(-0.4, 11.6)
ax.set_ylim(3.4, 10.9)
ax.axis("off")

X_M, X_S = 1.7, 8.7
ax.plot([X_M, X_M], [3.7, 10.0], color=C_BLUE, lw=2.2)
ax.plot([X_S, X_S], [3.7, 10.0], color=C_GREEN, lw=2.2)
ax.text(X_M, 10.15, "上位机（主站）", ha="center", fontsize=11, color=C_BLUE, fontweight="bold")
ax.text(X_S, 10.15, "PLC / 从站", ha="center", fontsize=11, color=C_GREEN, fontweight="bold")

ax.add_patch(Rectangle((0.55, 3.7), 1.05, 6.3, facecolor=C_GRAY, alpha=0.08, ec="none"))

cycles = [
    ("T1", "请求 FC03", "响应（RTT≈3ms）"),
    ("T2", "请求", "响应"),
    ("T3", "请求（等待 200ms）", None),
    ("T4", "重试请求", "响应 → 回到 Online"),
    ("T5", "请求", "响应"),
    ("T6", "请求", "响应"),
]
y = 9.55
step = 1.02
for name, req, rsp in cycles:
    ax.plot([0.7, X_M], [y, y], color="#aaa", lw=1, ls=":")
    ax.text(1.1, y, name, fontsize=9, color="#666", ha="center", va="center")

    ax.add_patch(FancyArrowPatch((X_M, y + 0.20), (X_S, y + 0.20), arrowstyle="-|>",
                                 mutation_scale=13, lw=1.6, color=C_BLUE,
                                 shrinkA=0, shrinkB=0))
    ax.text((X_M + X_S) / 2, y + 0.31, req, ha="center", fontsize=9, color=C_BLUE)
    if rsp:
        ax.add_patch(FancyArrowPatch((X_S, y - 0.22), (X_M, y - 0.22), arrowstyle="-|>",
                                     mutation_scale=13, lw=1.5, color=C_GREEN,
                                     ls="--", shrinkA=0, shrinkB=0))
        ax.text((X_M + X_S) / 2, y - 0.42, rsp, ha="center", fontsize=9,
                color=C_GREEN if "Online" not in rsp else C_ORANGE)
    else:
        ax.plot([X_M - 0.18, X_M + 0.18], [y - 0.12, y - 0.32], color=C_RED, lw=2.4)
        ax.plot([X_M - 0.18, X_M + 0.18], [y - 0.32, y - 0.12], color=C_RED, lw=2.4)
        ax.text((X_M + X_S) / 2, y - 0.40,
                "超时 200 ms 无响应 → 记 1 次失败，转 Degraded，下一拍继续发",
                ha="center", fontsize=9, color=C_RED)
    y -= step

ax.text(-0.35, 3.5,
        "周期由\"下一个节拍\"决定，不是\"上次完成后 +1ms\"。响应慢就在本拍内等，超时当失败过去，绝不阻塞下一拍。",
        fontsize=9.5, color="#333", va="bottom")

ax.set_title("周期轮询时序：请求 / 响应 / 超时 / 重连（时间自上而下）", fontsize=14, pad=10)
fig.tight_layout()
fig.savefig(os.path.join(OUT, "w1_fig3_轮询时序.png"), dpi=160)
plt.close(fig)


# ================= 图4：四种协议分层对比 =================
fig, ax = plt.subplots(figsize=(12.6, 6.6))
ax.set_xlim(0, 13.0)
ax.set_ylim(0, 7.4)
ax.axis("off")

cols = [
    ("Modbus RTU/TCP", C_BLUE, ["应用：功能码 + 寄存器模型\n03/04 读，06/16 写",
                                "表示：大端；位/字两套地址空间",
                                "会话：无（主从一问一答）",
                                "传输：RTU=串口 8N1\nTCP=502 端口",
                                "物理：RS485 双绞 / 以太网"]),
    ("三菱 MC 3E", C_ORANGE, ["应用：命令码 0401 批量读\n1401 批量写",
                              "表示：位软元件按 16 点打包",
                              "会话：无（帧里带网络号/站号）",
                              "传输：TCP/UDP 5007 或串口",
                              "物理：以太网 / RS422"]),
    ("西门子 S7", C_GREEN, ["应用：Read Var / Write Var\n多变量一次读",
                            "表示：大端；DB 块寻址\n优化块需符号访问",
                            "会话：COTP 连接 + PDU 协商",
                            "传输：ISO-on-TCP 102 端口",
                            "物理：以太网"]),
    ("OPC UA", C_RED, ["应用：信息模型\n节点 NodeId + 类型",
                       "表示：自带类型系统\n（结构体/数组）",
                       "会话：Session + Subscription\n（订阅，不是轮询）",
                       "传输：UA-TCP 4840\n或 HTTPS / 二进制",
                       "物理：以太网"]),
]

x0, w, gap = 0.15, 2.95, 0.28
layer_names = ["应用层 语义", "表示层 编解码", "会话层 连接语义", "传输层 端口", "物理层 介质"]
for i, name in enumerate(layer_names):
    ax.text(-0.05, 6.35 - i * 1.18, name, fontsize=9.5, ha="right", va="center", color="#666")

for ci, (title, color, cells) in enumerate(cols):
    x = x0 + ci * (w + gap)
    ax.add_patch(FancyBboxPatch((x, 6.85), w, 0.5, boxstyle="round,pad=0.02,rounding_size=0.08",
                                fc=color, ec=color, alpha=0.9))
    ax.text(x + w / 2, 7.1, title, ha="center", va="center", fontsize=11.5,
            color="white", fontweight="bold")
    for i, cell in enumerate(cells):
        y = 6.62 - i * 1.18
        ax.add_patch(Rectangle((x, y - 0.95), w, 0.95, fc=color, ec=color, alpha=0.10, lw=1.2))
        ax.add_patch(Rectangle((x, y - 0.95), w, 0.95, fc="none", ec=color, alpha=0.55, lw=1.1))
        ax.text(x + w / 2, y - 0.48, cell, ha="center", va="center", fontsize=8.6, color="#2C3E50")

ax.text(0.15, 0.12,
        "选型直觉：老设备/仪表/电表 → Modbus；日系 PLC（三菱/欧姆龙/基恩士）→ MC/SLMP；"
        "欧系 PLC（西门子/博途）→ S7；跨厂商、要语义和类型 → OPC UA。",
        fontsize=9.8, color="#333")
ax.set_title("四种工业通信协议的分层对比（同一个问题，四种说法）", fontsize=14, pad=10)
fig.tight_layout()
fig.savefig(os.path.join(OUT, "w1_fig4_协议栈对比.png"), dpi=160)
plt.close(fig)

print("done:", sorted(f for f in os.listdir(OUT) if f.startswith("w1_")))
