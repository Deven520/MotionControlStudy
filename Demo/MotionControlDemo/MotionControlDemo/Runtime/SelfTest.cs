using System.Diagnostics;
using System.IO;
using MotionControlDemo.Simulator;

namespace MotionControlDemo.Runtime;

/// <summary>
/// 无界面自检。验证四件事：
///   1. 梯形规划器的数值是否自洽（位移、速度、时间）
///   2. FIFO 空 / 满时出口速度的差异是否真的产生"停顿"
///   3. 连续模式与逐条模式的耗时比是否与理论一致
///   4. 伺服跟随误差是否落在 v·τ 量级
/// </summary>
public static class SelfTest
{
    /// <summary>
    /// 整个自检放到线程池执行，避免在 WPF UI 线程上同步等待造成死锁。
    /// 任何异常都写进日志，便于排查。
    /// </summary>
    public static int Run()
    {
        try
        {
            return RunCore();
        }
        catch (Exception ex)
        {
            var path = Path.Combine(AppContext.BaseDirectory, "selftest.log");
            try { File.WriteAllText(path, "EXCEPTION\r\n" + ex); } catch { }
            Console.WriteLine(ex);
            return 2;
        }
    }

    /// <summary>
    /// 自检主体：跑 5 组断言，收集日志，返回失败项数（0 = 全过）。
    ///
    /// 日志先攒在内存 List 里、最后一次性写文件，而不是边跑边写：
    /// ① 避免高频 IO 干扰计时（这些断言本身就是测耗时的）；
    /// ② 进程被中途杀掉时不会留下半截日志骗人。
    /// </summary>
    private static int RunCore()
    {
        var log = new List<string>();
        void Log(string s) => log.Add(s);

        int failures = 0;
        void Check(string name, bool ok, string detail)
        {
            Log($"{(ok ? "[PASS]" : "[FAIL]")} {name} — {detail}");
            if (!ok) failures++;
        }

        Log("==== 1. 规划器自洽性 ====");
        {
            var p = new TProfile(length: 100, vMax: 100, acc: 500, dec: 500, vEntry: 0, vExit: 0);
            // 加速 10 mm / 0.2 s，减速同理，匀速 80 mm / 0.8 s → 总 1.2 s
            Check("梯形总时间", Math.Abs(p.TotalTime - 1.2) < 0.01, $"{p.TotalTime:F4} s（期望 1.2）");
            Check("终点位移", Math.Abs(p.DistanceAt(p.TotalTime) - 100) < 1e-6, $"{p.DistanceAt(p.TotalTime):F4} mm");
            Check("峰值速度", Math.Abs(p.VPeak - 100) < 1e-6, $"{p.VPeak:F3} mm/s");
        }
        {
            var p = new TProfile(length: 2.5, vMax: 100, acc: 500, dec: 500, vEntry: 0, vExit: 0);
            // 三角形：vp = sqrt(L·a) = sqrt(1250) ≈ 35.36，时间 2·vp/a ≈ 0.1414
            Check("三角形峰值", Math.Abs(p.VPeak - Math.Sqrt(2.5 * 500)) < 0.01, $"{p.VPeak:F3} mm/s");
            Check("三角形时间", Math.Abs(p.TotalTime - 2 * p.VPeak / 500) < 1e-3, $"{p.TotalTime:F4} s");
        }
        {
            // 入口/出口都不为零 → 段间不停
            var p = new TProfile(length: 100, vMax: 100, acc: 500, dec: 500, vEntry: 100, vExit: 100);
            Check("段间不停的总时间", Math.Abs(p.TotalTime - 1.0) < 0.01, $"{p.TotalTime:F4} s（期望 1.0，比 vEntry=0 快 0.2 s）");
        }

        Log("");
        Log("==== 2. 停 / 不停 的对照（同一段长）====");
        {
            var stop = new TProfile(2.5, 100, 500, 500, 0, 0);
            var go = new TProfile(2.5, 100, 500, 500, 100, 100);
            Check("出口速度=0 时本段耗时更长", stop.TotalTime > go.TotalTime,
                  $"停 {stop.TotalTime * 1000:F1} ms vs 不停 {go.TotalTime * 1000:F1} ms");
        }

        Log("");
        Log("==== 3. 连续 vs 逐条（跑实机仿真）====");
        var job = new CircleJob { Radius = 40, Feed = 100, Acc = 500, Dec = 500 };
        int segments = MotionService.BuildCirclePoints(job).Count;
        double theoCont = MotionService.EstimateContinuousTime(job);
        double theoSeq = MotionService.EstimateSequentialTime(job);

        Log($"圆周 {job.Circumference:F2} mm，离散 {segments} 段，段长 {job.Circumference / segments:F3} mm");
        Log($"理论：连续 {theoCont:F2} s，逐条 {theoSeq:F2} s（比 {theoSeq / theoCont:F2}×）");

        double actCont = Measure(svc => svc.RunContinuous(job, CancellationToken.None), fifo: 64, job);
        double actSeq = Measure(svc => svc.RunSequential(job, CancellationToken.None), fifo: 64, job);

        Log($"实测：连续 {actCont:F2} s，逐条 {actSeq:F2} s（比 {actSeq / actCont:F2}×）");

        Check("连续模式接近理论值", Math.Abs(actCont - theoCont) / theoCont < 0.15,
              $"实测 {actCont:F2} / 理论 {theoCont:F2}");
        Check("逐条模式明显更慢", actSeq > actCont * 2,
              $"逐条 {actSeq:F2} s > 连续 {actCont:F2} s × 2");
        Check("逐条耗时接近理论值", Math.Abs(actSeq - theoSeq) / theoSeq < 0.2,
              $"实测 {actSeq:F2} / 理论 {theoSeq:F2}");

        Log("");
        Log("==== 4. 跟随误差量级 ====");
        {
            var card = new SimulatedCard();
            card.StartEngine();
            var x = card.GetAxis(0);
            var y = card.GetAxis(1);
            x.ServoEnable(true);
            y.ServoEnable(true);
            card.SetFifoCapacity(64);
            x.SetPosition(40);
            y.SetPosition(0);

            var svc = new MotionService(card);
            var cts = new CancellationTokenSource();
            var worker = new Thread(() =>
            {
                try { _ = svc.RunContinuous(job, cts.Token); }
                catch (OperationCanceledException) { }
                catch (Exception) { }
            })
            { IsBackground = true };
            worker.Start();

            Thread.Sleep(900);
            double e = Math.Abs(x.FollowingError);
            double v = x.CommandVel;
            cts.Cancel();

            // 稳态跟随误差 ≈ v · τ，τ = 5 ms
            double expect = v * 0.005;
            Check("跟随误差 ≈ v·τ", e > expect * 0.3 && e < expect * 3 + 0.05,
                  $"v={v:F1} mm/s，e={e:F3} mm，v·τ={expect:F3} mm");
            card.Dispose();
        }

        Log("");
        Log("==== 5. 下溢证据：入队 vs 执行 ====");
        {
            var card = new SimulatedCard();
            card.StartEngine();
            card.SetFifoCapacity(64);
            foreach (var a in card.Axes) a.ServoEnable(true);
            card.GetAxis(0).SetPosition(job.Radius);
            card.GetAxis(1).SetPosition(0);

            var pts = MotionService.BuildCirclePoints(job);
            var idx = new[] { 0, 1 };
            var sw = Stopwatch.StartNew();
            double fullAt = 0;

            for (int i = 0; i < pts.Count; i++)
            {
                card.Line2D(idx, pts[i].X, pts[i].Y, job.Feed, job.Acc, job.Dec);
                if (fullAt <= 0 && card.GroupFifoFree(idx) == 0) fullAt = sw.Elapsed.TotalSeconds;
            }
            double queueSec = sw.Elapsed.TotalSeconds;

            // 执行到中途采样一次"稳态段"（结束时读到的是末尾减速段，不能代表稳态）
            string midInfo = "-";
            double midT = 0;
            while (!card.GetAxis(0).PlanDone)
            {
                if (midT == 0 && sw.Elapsed.TotalSeconds > queueSec + 0.8)
                {
                    midInfo = card.Group.LastPlanInfo;
                    midT = card.Group.LastPlanTimeMs;
                }
                Thread.Sleep(2);
            }
            double doneSec = sw.Elapsed.TotalSeconds;

            Log($"缓冲瞬间填满 64 段用时 {fullAt:F2} s，100 段全部下发 {queueSec:F2} s，全部执行完 {doneSec:F2} s");
            Log($"执行中途稳态段：{midInfo} → T={midT:F0} ms（理论 25 ms）");
            Check("连续模式稳态段不减速", midT > 0 && midT < 30,
                  $"稳态段耗时 {midT:F0} ms（若缓冲下溢则退化为 141 ms 的三角形）");
            card.Dispose();
        }

        Log("");
        Log(failures == 0 ? "==== 全部通过 ====" : $"==== {failures} 项失败 ====");

        try { File.WriteAllLines(Path.Combine(AppContext.BaseDirectory, "selftest.log"), log); }
        catch { /* 忽略 */ }

        // 控制台只留一行 ASCII 摘要，避免中文在 GBK 管道里变乱码
        Console.WriteLine(failures == 0 ? "SELFTEST: ALL PASSED" : $"SELFTEST: {failures} FAILED (see selftest.log)");

        return failures == 0 ? 0 : 1;
    }

    /// <summary>
    /// 跑一次完整流程并返回真实耗时（秒）。每次都新建一张干净的卡，
    /// 保证两次测量互不污染 —— 共用一张卡会带来"轴还在动"的干扰。
    /// </summary>
    private static double Measure(Func<MotionService, bool> run, int fifo, CircleJob job)
    {
        var card = new SimulatedCard();
        card.StartEngine();
        card.SetFifoCapacity(fifo);

        foreach (var a in card.Axes) a.ServoEnable(true);
        card.GetAxis(0).SetPosition(job.Radius);
        card.GetAxis(1).SetPosition(0);

        var svc = new MotionService(card);
        var sw = Stopwatch.StartNew();
        run(svc);
        sw.Stop();

        card.Dispose();
        return sw.Elapsed.TotalSeconds;
    }
}
