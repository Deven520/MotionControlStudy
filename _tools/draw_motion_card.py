# -*- coding: utf-8 -*-
"""运动控制卡开发配图 v2"""
import os
import numpy as np
import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt
from matplotlib.patches import FancyBboxPatch, FancyArrowPatch, Rectangle

plt.rcParams["font.sans-serif"] = ["Microsoft YaHei", "SimHei"]
plt.rcParams["axes.unicode_minus"] = False

OUT = r"D:\Projects\运控学习\assets"
os.makedirs(OUT, exist_ok=True)

C_BLUE, C_RED, C_GREEN, C_ORANGE, C_GRAY = "#2C6FB5", "#C0392B", "#1E8449", "#B7791F", "#555555"
C_PURPLE, C_TEAL = "#6C3483", "#117A65"


def box(ax, x, y, w, h, text, fc, ec, fs=10, tc="#1a1a1a", bold=False, r=0.12):
    ax.add_patch(FancyBboxPatch((x, y), w, h, boxstyle=f"round,pad=0.02,rounding_size={r}",
                                facecolor=fc, edgecolor=ec, lw=1.5))
    ax.text(x + w / 2, y + h / 2, text, ha="center", va="center", fontsize=fs,
            color=tc, fontweight="bold" if bold else "normal", linespacing=1.6)


def arrow(ax, p1, p2, color, lw=1.8, style="-|>", ms=15, ls="-"):
    ax.add_patch(FancyArrowPatch(p1, p2, arrowstyle=style, mutation_scale=ms,
                                 lw=lw, color=color, linestyle=ls,
                                 shrinkA=2, shrinkB=2))


# ================= 图1：控制卡在系统中的位置与职责 =================
fig, ax = plt.subplots(figsize=(13.6, 8.4))
ax.set_xlim(0, 13.6)
ax.set_ylim(0, 8.4)
ax.axis("off")

ax.text(0.6, 8.30, "运动控制卡在设备中的位置：谁在什么时候干活", fontsize=14.5,
        fontweight="bold", color="#1a1a1a", va="top")

LX, LW = 0.6, 5.6
RX = 7.0

layers = [
    (6.35, 1.20, "上位机  PC / 工控机\nC# + WPF  ·  Windows 非实时",
     "#EAF2FB", C_BLUE, "周期：10~50 ms 都不影响精度\n干什么：界面、配方、轨迹点生成、\n报警显示、数据记录、MES 对接\n不干什么：不做每个周期位置计算"),
    (4.60, 1.10, "运动控制卡  Motion Card\nDSP / FPGA  ·  硬实时",
     "#FDF0E6", C_ORANGE, "周期：1 ms 常规，250~500 μs 高速\n干什么：插补运算、位置闭环、IO 时序、\n高速比较输出、探针锁存、回零搜索\n这是「实时性」真正发生的地方"),
    (3.00, 0.92, "伺服驱动器  Servo Drive\n电流环 / 速度环",
     "#EAF7EE", C_GREEN, "周期：电流环 1~4 kHz，速度环 200~500 Hz\n干什么：把位置指令变成电流，驱动电机\n接收：脉冲+方向 / ±10V 模拟量 / 总线"),
    (1.42, 0.92, "伺服电机 + 机械\n编码器反馈闭环",
     "#F4ECF7", C_PURPLE, "输出：转矩 → 转速 → 位置\n反馈：编码器（增量 / 绝对值）\n传动：丝杠 / 齿轮齿条 / 同步带"),
]

for y, h, t, fc, ec, note in layers:
    box(ax, LX, y, LW, h, t, fc, ec, fs=11, bold=True)
    ax.text(RX, y + h - 0.06, note, fontsize=9.4, color=C_GRAY, va="top", ha="left",
            linespacing=1.65)

arrow(ax, (LX + LW / 2, 6.35), (LX + LW / 2, 5.72), C_BLUE, lw=2.4, ms=18)
ax.text(LX + LW / 2 + 0.15, 6.02, "PCIe / PCI / 千兆网 / USB", fontsize=8.8,
        color=C_BLUE, va="center", ha="left")

arrow(ax, (LX + LW / 2, 4.60), (LX + LW / 2, 3.94), C_ORANGE, lw=2.4, ms=18)
ax.text(LX + LW / 2 + 0.15, 4.26, "脉冲+方向 / ±10V / EtherCAT", fontsize=8.8,
        color=C_ORANGE, va="center", ha="left")

arrow(ax, (LX + LW / 2, 3.00), (LX + LW / 2, 2.36), C_GREEN, lw=2.4, ms=18)
ax.text(LX + LW / 2 + 0.15, 2.67, "三相动力线 + 编码器线", fontsize=8.8,
        color=C_GREEN, va="center", ha="left")

ax.text(0.6, 0.62,
        "一句话：把「每个控制周期必须算完」的事，从 Windows 挪到卡里。\n"
        "所以上位机代码的抖动、GC、界面卡顿，都不会影响轨迹精度——这是控制卡方案最大的价值。",
        fontsize=10.2, color="#1a1a1a", va="center", ha="left", linespacing=1.9,
        bbox=dict(boxstyle="round,pad=0.5", facecolor="#FFF9E6", edgecolor=C_ORANGE, lw=1.2))

fig.savefig(os.path.join(OUT, "mc_fig1_系统位置.png"), dpi=170, bbox_inches="tight",
            facecolor="white")
plt.close(fig)


# ================= 图2：缓冲区深度 vs 速度 =================
fig, (ax1, ax2) = plt.subplots(2, 1, figsize=(13.2, 7.2), sharex=True,
                               gridspec_kw={"height_ratios": [1, 1.15], "hspace": 0.15})
t = np.linspace(0, 10, 4001)

depth = np.zeros_like(t)
for i, tt in enumerate(t):
    if tt < 0.35:
        depth[i] = 0
    elif tt < 0.50:
        depth[i] = 8 * (tt - 0.35) / 0.15          # 预装
    elif tt < 2.60:
        depth[i] = 8 * (2.60 - tt) / 2.10          # 消耗，t=2.6 恰好到 0
    elif tt < 3.60:
        depth[i] = 0                                # 下溢空转
    elif tt < 5.20:
        depth[i] = 8 * (tt - 3.60) / 1.60          # 补给
    elif tt < 8.00:
        depth[i] = 8
    else:
        depth[i] = max(0, 8 * (1 - (tt - 8.00) / 2.10))

ax1.fill_between(t, 0, depth, color=C_BLUE, alpha=0.20)
ax1.plot(t, depth, color=C_BLUE, lw=2.0)
ax1.axhline(8, color=C_GRAY, lw=1.0, ls=":")
ax1.text(0.10, 8.22, "缓冲区深度上限（如 8 条）", fontsize=8.8, color=C_GRAY, va="bottom")
ax1.set_ylim(-0.5, 9.8)
ax1.set_yticks([0, 4, 8])
ax1.set_ylabel("缓冲区内\n待执行指令数", fontsize=9.8, color="#1a1a1a")
ax1.set_title("运动控制卡的指令流水：缓冲深度决定了运动是否连续", fontsize=13.5,
              fontweight="bold", pad=12)

ax1.annotate("", xy=(0.9, 0.28), xytext=(2.35, 0.28),
             arrowprops=dict(arrowstyle="<->", color=C_ORANGE, lw=1.4))
ax1.text(1.62, 0.52, "消耗快于补给", fontsize=9, color=C_ORANGE, ha="center")

ax1.text(4.72, 3.95, "下溢（Buffer Underflow）", fontsize=9.8, color=C_RED,
         fontweight="bold", ha="left", va="center")
ax1.text(4.72, 3.38, "卡里没指令了 → 只能停", fontsize=9.2, color=C_RED,
         ha="left", va="center")
ax1.annotate("", xy=(3.06, 0.12), xytext=(4.65, 3.15),
             arrowprops=dict(arrowstyle="-|>", color=C_RED, lw=1.4,
                             connectionstyle="arc3,rad=0.22"))

ax1.text(5.55, 5.65, "补给跟上 → 又恢复连续", fontsize=9.4, color=C_GREEN,
         ha="left", va="center")

ax1.annotate("上位机再次供给不足", xy=(9.2, 0.06), xytext=(8.55, 3.2),
             fontsize=9.2, color=C_RED, linespacing=1.5,
             arrowprops=dict(arrowstyle="-|>", color=C_RED, lw=1.3,
                             connectionstyle="arc3,rad=-0.15"))

# 速度曲线（带加减速）
v = np.zeros_like(t)
for i, tt in enumerate(t):
    if tt < 0.50:
        v[i] = 0
    elif tt < 0.80:
        v[i] = 100 * (tt - 0.50) / 0.30
    elif tt < 2.60:
        v[i] = 100
    elif tt < 3.00:
        v[i] = 100 * (3.00 - tt) / 0.40
    elif tt < 3.60:
        v[i] = 0
    elif tt < 4.00:
        v[i] = 100 * (tt - 3.60) / 0.40
    elif tt < 8.00:
        v[i] = 100
    elif tt < 8.45:
        v[i] = 100 * (8.45 - tt) / 0.45
    else:
        v[i] = 0

ax2.plot(t, v, color=C_RED, lw=2.4)
ax2.fill_between(t, 0, v, color=C_RED, alpha=0.09)
ax2.set_ylim(-8, 132)
ax2.set_xlim(0, 10)
ax2.set_xlabel("时间 (s)", fontsize=10)
ax2.set_ylabel("实际速度\n(% 指令速度)", fontsize=9.8, color="#1a1a1a")
ax2.set_yticks([0, 50, 100])

ax2.axvspan(2.60, 4.00, color=C_RED, alpha=0.06)
ax2.annotate("停顿痕\n速度掉到 0 再重新爬升",
             xy=(3.30, 6), xytext=(4.55, 52),
             fontsize=9.6, color=C_RED, fontweight="bold", ha="left", va="center",
             linespacing=1.7,
             arrowprops=dict(arrowstyle="-|>", color=C_RED, lw=1.5,
                             connectionstyle="arc3,rad=0.22"))

ax2.text(4.55, 20, "表面看：加工面出现接刀痕、工件抖动一下\n根因：上位机「一条指令一次调用」，发一条、卡里执行一条",
         fontsize=9.2, color="#1a1a1a", ha="left", va="center", linespacing=1.7)

ax2.text(6.05, 112, "正确做法：一次写入整段路径的全部指令\n（或边执行边补，让深度始终 > 0）",
         fontsize=9.4, color=C_GREEN, ha="left", va="center", linespacing=1.6,
         bbox=dict(boxstyle="round,pad=0.35", facecolor="#EAF7EE",
                   edgecolor=C_GREEN, lw=1.0))

for a in (ax1, ax2):
    a.grid(alpha=0.22, ls="--", lw=0.8)
    for s in ("top", "right"):
        a.spines[s].set_visible(False)
ax1.tick_params(labelbottom=False)

fig.savefig(os.path.join(OUT, "mc_fig2_指令缓冲.png"), dpi=170, bbox_inches="tight",
            facecolor="white")
plt.close(fig)


# ================= 图3：轴状态机 + 五种控制模式 =================
fig, ax = plt.subplots(figsize=(13.6, 7.4))
ax.set_xlim(0, 13.6)
ax.set_ylim(0, 7.4)
ax.axis("off")

ax.text(0.4, 7.28, "轴的状态机与五种控制模式（以主流控制卡 API 语义为例）", fontsize=14,
        fontweight="bold", va="top")

states = {
    "Disabled":  (1.00, 5.30, "Disabled\n伺服未使能", "#F2F3F4", C_GRAY),
    "Ready":     (1.00, 3.88, "Ready\n已使能·待命", "#EAF2FB", C_BLUE),
    "Moving":    (3.35, 3.88, "Moving\n运动执行中", "#FDF0E6", C_ORANGE),
    "Arrived":   (5.60, 5.30, "Arrived\n到位·规划结束", "#EAF7EE", C_GREEN),
    "Error":     (3.35, 2.02, "Error\n报警/超差/限位", "#FDECEA", C_RED),
}
W, H = 1.85, 0.86
for k, (x, y, t_, fc, ec) in states.items():
    box(ax, x, y, W, H, t_, fc, ec, fs=9.4, bold=True)

arrow(ax, (1.93, 5.30), (1.93, 4.74), C_GREEN, ls="--")
ax.text(2.02, 5.02, "ServoOn", fontsize=8.4, color=C_GREEN, va="center")

arrow(ax, (2.85, 4.31), (3.35, 4.31), C_ORANGE)
ax.text(3.10, 4.42, "Start", fontsize=8.4, color=C_ORANGE, ha="center", va="bottom")

arrow(ax, (5.20, 4.45), (5.78, 5.30), C_GREEN)
ax.text(5.86, 4.58, "规划结束", fontsize=8.4, color=C_GREEN, ha="left", va="center")

# 下一段指令：从 Arrived 顶部绕回 Moving 顶部
ax.plot([6.52, 6.52], [6.16, 6.60], color=C_BLUE, lw=1.5, ls="--")
ax.plot([6.52, 4.27], [6.60, 6.60], color=C_BLUE, lw=1.5, ls="--")
arrow(ax, (4.27, 6.60), (4.27, 4.76), C_BLUE, ls="--", lw=1.5)
ax.text(5.40, 6.66, "缓冲里还有下一段 → 直接进 Moving（不停顿）", fontsize=8.6,
        color=C_BLUE, ha="center", va="bottom")

arrow(ax, (2.85, 2.45), (3.35, 2.45), C_RED, ls="--")
ax.text(2.80, 2.55, "任意状态", fontsize=8.2, color=C_RED, ha="right", va="bottom")

arrow(ax, (4.28, 2.88), (4.28, 3.88), C_GREEN, ls="--")
ax.text(4.38, 3.36, "Clear + ReHome", fontsize=8.2, color=C_GREEN, va="center")

ax.text(1.00, 1.55, "重点：Moving 的语义是「规划在跑」，不是「电机在动」。\n"
                    "规划结束时电机可能还在走最后一点距离——所以「到位」要判双条件：\n"
                    "规划结束（API 返回） + 跟随误差进入窗口。",
         fontsize=9.2, color="#1a1a1a", va="top", linespacing=1.85,
         bbox=dict(boxstyle="round,pad=0.42", facecolor="#FFF9E6",
                   edgecolor=C_ORANGE, lw=1.0))

ax.text(7.95, 6.62, "五种控制模式：选对了就是一行代码，选错了要重写", fontsize=11,
        fontweight="bold", color="#1a1a1a", va="top")

modes = [
    ("点位运动  PTP", "移到目标位置就停", "轴无关，上料/换刀/回原点后定位", C_BLUE),
    ("连续 / 速度", "按指定速度一直走，直到 Stop", "手动点动、卷绕、追剪的从轴", C_TEAL),
    ("插补  Interp", "多轴按指定路径合成运动", "直线/圆弧/螺旋；XY 平台、点胶、切割", C_ORANGE),
    ("电子齿轮  Gear", "从轴位置 = 主轴位置 × 比例", "飞剪、双轴同步、传送带跟随", C_PURPLE),
    ("电子凸轮  Cam", "从轴位置 = f(主轴位置)，任意曲线", "旋盖、包装机、追剪变速段", C_RED),
]
yy = 6.05
for name, one, scene, c in modes:
    ax.add_patch(Rectangle((7.95, yy - 0.74), 0.09, 0.74, facecolor=c, edgecolor="none"))
    ax.text(8.20, yy - 0.04, name, fontsize=10, fontweight="bold", color=c, va="top")
    ax.text(8.20, yy - 0.40, f"{one}   ·   {scene}", fontsize=8.8, color=C_GRAY,
            va="top", ha="left")
    yy -= 0.97

fig.savefig(os.path.join(OUT, "mc_fig3_轴状态与模式.png"), dpi=170, bbox_inches="tight",
            facecolor="white")
plt.close(fig)


# ================= 图4：高速比较输出与探针锁存 =================
fig, axes = plt.subplots(4, 1, figsize=(13.2, 7.8), sharex=True,
                         gridspec_kw={"height_ratios": [1.55, 0.85, 1.0, 0.95],
                                      "hspace": 0.20})

# --- 运动学：0.8s 起步，a=400 mm/s²，vmax=40 mm/s，走 100 mm ---
dt = 0.0005
t = np.arange(0, 6, dt)
a_max, v_max, dist = 400.0, 40.0, 100.0
t_acc = v_max / a_max
pos, vel, vt = [], [], 0.0
p = 0.0
d_start, d_end = 0.8, 0.8 + 2 * t_acc + (dist - v_max * t_acc) / v_max
for tt in t:
    if tt < d_start:
        vt, p = 0.0, 0.0
    elif tt < d_end:
        tau = tt - d_start
        if tau < t_acc:
            vt = a_max * tau
        elif tau < (d_end - d_start - t_acc):
            vt = v_max
        else:
            vt = max(0.0, v_max - a_max * (tau - (d_end - d_start - t_acc)))
        p += vt * dt
    else:
        vt = 0.0
    pos.append(p)
    vel.append(vt)
pos, vel = np.array(pos), np.array(vel)

a0, a1, a2, a3 = axes

a0.plot(t, pos, color=C_BLUE, lw=2.4)
a0.set_ylabel("位置\n(mm)", fontsize=9.6)
a0.set_ylim(-8, 118)
for pv, lab in ((40.0, "比较点 P1 = 40 mm"), (70.0, "比较点 P2 = 70 mm")):
    a0.axhline(pv, color=C_ORANGE, lw=1.1, ls="--")
    a0.text(4.9, pv + 3.5, lab, fontsize=8.8, color=C_ORANGE, va="bottom", ha="left")
a0.set_title("控制卡独有的硬实时能力：高速比较输出 / 探针锁存（PLC 很难做到）",
             fontsize=13.5, fontweight="bold", pad=12)

a1.plot(t, vel, color=C_GREEN, lw=2.2)
a1.fill_between(t, 0, vel, color=C_GREEN, alpha=0.14)
a1.set_ylabel("速度\n(mm/s)", fontsize=9.6)
a1.set_ylim(-5, 52)

idx1 = np.argmax(pos >= 40.0)
idx2 = np.argmax(pos >= 70.0)
out = ((pos >= 40.0) & (pos < 70.0)).astype(float)
a2.step(t, out, color=C_RED, lw=2.2, where="post")
a2.set_ylabel("比较输出\nDO 状态", fontsize=9.6)
a2.set_ylim(-0.35, 1.5)
a2.set_yticks([0, 1])
a2.set_yticklabels(["OFF", "ON"])
a2.annotate("跨过 P1 置 ON，跨过 P2 置 OFF\n由卡内比较器在 1 ms 周期内完成，与上位机、与 Windows 无关",
            xy=(t[idx2] + 0.03, 0.98), xytext=(3.55, 0.60),
            fontsize=8.8, color=C_RED, va="center", ha="left", linespacing=1.6,
            arrowprops=dict(arrowstyle="-|>", color=C_RED, lw=1.3,
                            connectionstyle="arc3,rad=-0.22"))

# 探针：外部信号在 pos ≈ 54 mm 处到来
probe_target = 54.0
ip = np.argmax(pos >= probe_target)
tp = t[ip]
a3.axhline(0, color=C_GRAY, lw=1.0)
a3.plot([tp, tp], [-0.05, 1.28], color=C_PURPLE, lw=2.0, ls="--")
a3.text(tp - 0.10, 1.20, "外部探针信号到来（工件边缘、色标、机械碰块）", fontsize=8.8,
        color=C_PURPLE, ha="right", va="center")
a3.annotate("", xy=(tp, 1.28), xytext=(tp - 0.001, 1.28),
            arrowprops=dict(arrowstyle="-|>", color=C_PURPLE, lw=1.6))
a3.plot([tp, 5.6], [0.42, 0.42], color=C_PURPLE, lw=1.2, ls=":")
a3.text(tp + 0.12, 0.52, f"锁存位置 = {probe_target:.1f} mm（真实值由硬件锁存，精度到 1 个编码器脉冲）",
        fontsize=8.8, color=C_PURPLE, va="bottom", ha="left")
a3.set_ylabel("探针\n锁存", fontsize=9.6)
a3.set_ylim(-0.35, 1.55)
a3.set_yticks([])
a3.set_xlabel("时间 (s)", fontsize=10)
a3.set_xlim(0, 6)

for a in axes:
    a.grid(alpha=0.2, ls="--", lw=0.8)
    for s in ("top", "right"):
        a.spines[s].set_visible(False)

fig.savefig(os.path.join(OUT, "mc_fig4_比较输出与探针.png"), dpi=170,
            bbox_inches="tight", facecolor="white")
plt.close(fig)

print("done")
