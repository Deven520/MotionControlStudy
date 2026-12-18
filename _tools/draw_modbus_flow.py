# -*- coding: utf-8 -*-
"""Modbus 交互过程配图 v2"""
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


# ================= 图1：一次 TCP 事务的完整阶段 =================
fig, ax = plt.subplots(figsize=(13.4, 5.8))
ax.set_xlim(0, 13.4)
ax.set_ylim(0.25, 6.9)
ax.axis("off")

Y_C, Y_S = 5.4, 2.0
ax.plot([0.6, 12.8], [Y_C, Y_C], color=C_BLUE, lw=2.2)
ax.plot([0.6, 12.8], [Y_S, Y_S], color=C_GREEN, lw=2.2)
ax.text(0.6, Y_C + 0.14, "上位机（客户端 / 主站）", fontsize=11, color=C_BLUE,
        fontweight="bold", va="bottom")
ax.text(0.6, Y_S - 0.14, "PLC（服务器 / 从站）", fontsize=11, color=C_GREEN,
        fontweight="bold", va="top")

T0, T1, T2, T3, T4, T5 = 1.2, 2.6, 4.2, 6.4, 8.0, 9.6


def thin_bar(x0, x1, y, color):
    ax.add_patch(Rectangle((x0, y - 0.07), x1 - x0, 0.14, facecolor=color,
                           alpha=0.55, ec="none"))


thin_bar(T0, T1, Y_C, C_BLUE)
thin_bar(T1, T4, Y_C, C_BLUE)
thin_bar(T4, T5, Y_C, C_BLUE)
thin_bar(T2, T3, Y_S, C_GREEN)

ax.text(1.2, Y_C + 0.78, "① 组帧\nTID++ / MBAP / PDU", fontsize=9.2,
        ha="left", va="bottom", color=C_BLUE, linespacing=1.5)
ax.text(3.1, Y_C + 0.78, "④ 等待响应（超时 200~500 ms）", fontsize=9.2,
        ha="left", va="bottom", color=C_BLUE)
ax.text(9.75, Y_C - 0.42, "⑥ 校验解析\nTID / FC / 长度 / 数据", fontsize=9.2,
        ha="left", va="top", color=C_BLUE, linespacing=1.5)
ax.text(5.3, Y_S - 0.30, "③ 排队等通信任务（受 PLC 扫描周期影响，5~20 ms）",
        fontsize=9.2, ha="center", va="top", color=C_GREEN)

ax.add_patch(FancyArrowPatch((T1, Y_C - 0.07), (T2, Y_S + 0.07), arrowstyle="-|>",
                             mutation_scale=15, lw=1.8, color=C_BLUE,
                             shrinkA=0, shrinkB=0))
ax.text((T1 + T2) / 2 - 0.12, (Y_C + Y_S) / 2 + 0.12, "② 请求 12 字节", fontsize=9.5,
        color=C_BLUE, ha="right", va="bottom",
        bbox=dict(fc="white", ec="none", pad=1.5))

ax.add_patch(FancyArrowPatch((T3, Y_S + 0.07), (T4, Y_C - 0.07), arrowstyle="-|>",
                             mutation_scale=15, lw=1.8, color=C_GREEN, ls="--",
                             shrinkA=0, shrinkB=0))
ax.text((T3 + T4) / 2 + 0.12, (Y_C + Y_S) / 2 - 0.10, "⑤ 响应 9 字节", fontsize=9.5,
        color=C_GREEN, ha="left", va="top",
        bbox=dict(fc="white", ec="none", pad=1.5))

for x, name in [(T0, "t0"), (T1, "t1"), (T2, "t2"), (T3, "t3"), (T4, "t4"), (T5, "t5")]:
    ax.plot([x, x], [0.62, 0.84], color="#999", lw=1.2)
    ax.text(x, 0.46, name, fontsize=9, color="#666", ha="center")

ax.annotate("", xy=(T1, 1.28), xytext=(T4, 1.28),
            arrowprops=dict(arrowstyle="<->", color=C_RED, lw=1.5))
ax.text((T1 + T4) / 2, 1.14, "RTT：现场 1 ms ~ 50 ms 都算正常", fontsize=9.2,
        color=C_RED, ha="center", va="top")

ax.set_title("Modbus TCP 一次完整事务的 6 个阶段（一帧请求换一帧应答，事务之间必须串行）",
             fontsize=14.5, pad=14, loc="left", x=0.02)
fig.tight_layout()
fig.savefig(os.path.join(OUT, "w1b_fig1_事务阶段.png"), dpi=160)
plt.close(fig)


# ================= 图2：一次请求的三种结局 =================
fig, ax = plt.subplots(figsize=(13.4, 5.4))
ax.set_xlim(0, 13.4)
ax.set_ylim(0, 5.6)
ax.axis("off")

BW, BH, GAP = 2.05, 0.95, 0.42


def flow_row(y, color, tag, steps, tag_color):
    x = 0.55
    ax.add_patch(FancyBboxPatch((0.05, y - BH / 2), 0.42, BH,
                                boxstyle="round,pad=0.02,rounding_size=0.06",
                                fc=tag_color, ec=tag_color, alpha=0.9))
    ax.text(0.26, y, tag, fontsize=9.5, color="white", ha="center", va="center",
            rotation=90, fontweight="bold")
    for i, s in enumerate(steps):
        last = i == len(steps) - 1
        ax.add_patch(FancyBboxPatch((x, y - BH / 2), BW, BH,
                                    boxstyle="round,pad=0.02,rounding_size=0.08",
                                    fc=color if last else "white", ec=color, lw=1.5))
        ax.text(x + BW / 2, y, s, fontsize=8.8, ha="center", va="center",
                color="white" if last else "#2C3E50", linespacing=1.4)
        if not last:
            ax.add_patch(FancyArrowPatch((x + BW + 0.04, y), (x + BW + GAP - 0.04, y),
                                         arrowstyle="-|>", mutation_scale=12, lw=1.4,
                                         color="#888", shrinkA=0, shrinkB=0))
        x += BW + GAP


flow_row(4.55, C_GREEN, "正常", ["主站组帧\nTID / FC03 / 地址+数量",
                                "从站地址匹配\n功能码支持",
                                "执行读操作", "响应 FC=03\n字节数 + 数据",
                                "校验通过\n得到数值"], C_GREEN)
flow_row(3.0, C_ORANGE, "异常", ["主站组帧\n地址算错了一格",
                                 "从站地址匹配\n但地址越界",
                                 "不执行", "异常响应\nFC=0x83 + 码 02",
                                 "抛 ModbusException\n(链路是好的)"], C_ORANGE)
flow_row(1.45, C_RED, "无响应", ["主站发送\n等待超时 200 ms",
                                 "从站断电 / 地址错\n/ 网关不通",
                                 "保持沉默", "200 ms 到点\n无任何字节",
                                 "TimeoutException\n记 1 次失败"], C_RED)

ax.text(0.35, 0.28,
        "现场排查第一分叉点：异常响应 ≠ 超时。前者说明链路完全正常、只是请求内容不对（先查地址基址、数量）；"
        "后者才是链路/设备问题。",
        fontsize=9.6, color="#C0392B", va="bottom")

ax.set_title("同一个请求的三种结局（第四种：收到了但 TID/CRC 不对，按帧错误丢弃并重发）",
             fontsize=14, pad=12, loc="left", x=0.02)
fig.tight_layout()
fig.savefig(os.path.join(OUT, "w1b_fig2_三种结局.png"), dpi=160)
plt.close(fig)


# ================= 图3：RS485 多从站总线仲裁 =================
fig, ax = plt.subplots(figsize=(13.4, 5.6))
ax.set_xlim(0, 13.4)
ax.set_ylim(0.2, 4.9)
ax.axis("off")

Y_BUS = 3.0
ax.plot([0.35, 13.05], [Y_BUS, Y_BUS], color=C_GRAY, lw=3.4, solid_capstyle="butt")

blocks = [
    (0.70, 2.30, True, "主站 → 1# 请求 8B", C_BLUE),
    (2.50, 3.80, False, "1# → 主站 响应 7B", C_GREEN),
    (4.10, 5.70, True, "主站 → 2# 请求 8B", C_BLUE),
    (5.90, 8.10, False, "2# 沉默（断电 / 地址不存在）", C_RED),
    (8.30, 9.90, True, "主站 → 2# 重试 8B", C_BLUE),
    (10.10, 11.40, False, "2# → 主站 响应 7B", C_GREEN),
    (11.70, 13.00, True, "主站 → 3# 请求 12B", C_BLUE),
]

for x0, x1, up, text, color in blocks:
    h = 0.34
    y = Y_BUS if up else Y_BUS - h
    ax.add_patch(Rectangle((x0, y), x1 - x0, h, facecolor=color, ec=color, lw=1.3,
                           alpha=0.30))
    ax.plot([x0, x0], [Y_BUS - 0.42, Y_BUS + 0.42], color="#aaa", lw=1.2, ls="--")
    if up:
        ax.text(x0 + 0.08, y + h + 0.07, text, fontsize=8.8, color="#1d3f66", va="bottom")
    else:
        ax.text(x0 + 0.08, y - 0.07, text, fontsize=8.8, color="#7a2f2f", va="top")

ax.plot([8.10, 8.10], [Y_BUS - 0.42, Y_BUS + 0.42], color="#aaa", lw=1.2, ls="--")

ax.annotate("", xy=(5.9, 4.05), xytext=(8.1, 4.05),
            arrowprops=dict(arrowstyle="<->", color=C_RED, lw=1.4, ls=":"))
ax.text(7.0, 4.12, "这 200 ms 总线空闲，但整条总线的节拍都被它拖住了",
        fontsize=9.0, color=C_RED, ha="center", va="bottom")

ax.text(0.35, 4.62, "RS485 差分对：半双工，同一时刻只能有一个设备在说话", fontsize=9.8,
        color="#333", va="bottom")

ax.text(0.4, 2.05,
        "五条硬规则\n"
        "1. 从站地址不匹配就完全不吭声——所以\"地址填错\"和\"设备不存在\"在现场现象一模一样，都是超时。\n"
        "2. 帧内字符间隔 > 1.5 字符 → 从站认为帧损坏并丢弃；帧间静默 > 3.5 字符 → 才算一帧结束。\n"
        "3. 广播地址 0：所有从站执行但不回应（只能用于写，读广播没有意义）。\n"
        "4. 一个从站慢，整条总线都慢。共享总线不存在\"并发\"，只有\"排队\"。\n"
        "5. 多从站时把超时设短一点（100~200 ms），让坏节点快速失败，别拖累好节点。",
        fontsize=9.4, va="top", color="#2C3E50", linespacing=1.7)

ax.set_title("RS485 上多从站轮询的交互：总线独占 + 帧间隙 + 一个坏节点拖累全线",
             fontsize=14, pad=12, loc="left", x=0.02)
fig.tight_layout()
fig.savefig(os.path.join(OUT, "w1b_fig3_多从站仲裁.png"), dpi=160)
plt.close(fig)

print("done:", sorted(f for f in os.listdir(OUT) if f.startswith("w1b_")))
