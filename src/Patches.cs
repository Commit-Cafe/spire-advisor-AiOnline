#nullable disable
using System;
using System.Diagnostics;
using System.Threading;

namespace SpireAdvisorAiOnline
{
    /// <summary>
    /// 给 CoopBots.Kernel.CombatSolver106Host.SolveSeat 加时间/节点上限，并记录真实耗时。
    /// 该方法在主线程被同步调用（BotRuntime.Tick -> CombatSolver106Driver.Choose），
    /// 每次调用都会冻结画面，预算默认 1000ms/座位。
    /// </summary>
    internal static class SolveSeatPatch
    {
        [ThreadStatic]
        private static long _start;

        internal static void Prefix(ref int budgetMilliseconds, ref int maxExpandedNodes)
        {
            _start = Stopwatch.GetTimestamp();

            if (ModConfig.SolveBudgetCapMs > 0 && budgetMilliseconds > ModConfig.SolveBudgetCapMs)
            {
                budgetMilliseconds = ModConfig.SolveBudgetCapMs;
            }

            if (ModConfig.SolveMaxNodesCap > 0 && maxExpandedNodes > ModConfig.SolveMaxNodesCap)
            {
                maxExpandedNodes = ModConfig.SolveMaxNodesCap;
            }
        }

        internal static void Postfix()
        {
            long start = _start;
            _start = 0;
            if (start == 0)
            {
                return;
            }

            PerfMetrics.AddSolve((Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency);
        }
    }

    /// <summary>
    /// 测量 CoopBots.BotRuntime.Tick（每帧主线程）的真实开销，只测量、不改变行为。
    /// </summary>
    internal static class BotTickProbe
    {
        [ThreadStatic]
        private static long _start;

        internal static void Prefix()
        {
            _start = Stopwatch.GetTimestamp();
        }

        internal static void Postfix()
        {
            long start = _start;
            _start = 0;
            if (start == 0)
            {
                return;
            }

            PerfMetrics.AddTick((Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency);
        }
    }

    /// <summary>
    /// 帧时间探针：统计 NRun._Process 相邻两帧的间隔。
    /// </summary>
    internal static class FrameProbe
    {
        private static long _last;

        internal static void Postfix()
        {
            long now = Stopwatch.GetTimestamp();
            long prev = Interlocked.Exchange(ref _last, now);
            if (prev == 0)
            {
                return;
            }

            PerfMetrics.AddFrame((now - prev) * 1000.0 / Stopwatch.Frequency);
        }
    }
}
