#nullable disable
using System;
using System.Diagnostics;

namespace SpireAdvisorAiOnline
{
    /// <summary>
    /// 按固定时间窗口聚合帧时间 / CoopBots Tick / cs106 求解耗时，
    /// 只有出现明显卡顿或发生求解时才写一行，避免日志本身拖慢游戏。
    /// </summary>
    internal static class PerfMetrics
    {
        private static readonly object Gate = new object();

        private static long _windowStart = Stopwatch.GetTimestamp();

        private static int _frames;
        private static int _framesSlow33;
        private static int _framesSlow100;
        private static double _frameSum;
        private static double _frameMax;

        private static int _ticks;
        private static double _tickSum;
        private static double _tickMax;

        // 主线程上的同步求解（后台求解启用后应该接近 0）
        private static int _solves;
        private static double _solveSum;
        private static double _solveMax;

        // 后台线程上的搜索
        private static int _asyncSolves;
        private static double _asyncSum;
        private static double _asyncMax;

        // CoopBots 来要结果时直接拿到缓存的次数；门控让机器人原地等待的帧数
        private static int _cacheHits;
        private static int _waitFrames;

        internal static void AddFrame(double ms)
        {
            lock (Gate)
            {
                _frames++;
                _frameSum += ms;
                if (ms > _frameMax)
                {
                    _frameMax = ms;
                }

                if (ms > 33.4)
                {
                    _framesSlow33++;
                }

                if (ms > 100.0)
                {
                    _framesSlow100++;
                }

                MaybeFlush();
            }
        }

        internal static void AddTick(double ms)
        {
            lock (Gate)
            {
                _ticks++;
                _tickSum += ms;
                if (ms > _tickMax)
                {
                    _tickMax = ms;
                }
            }
        }

        internal static void AddSolve(double ms)
        {
            lock (Gate)
            {
                _solves++;
                _solveSum += ms;
                if (ms > _solveMax)
                {
                    _solveMax = ms;
                }
            }
        }

        internal static void AddAsyncSolve(double ms)
        {
            lock (Gate)
            {
                _asyncSolves++;
                _asyncSum += ms;
                if (ms > _asyncMax)
                {
                    _asyncMax = ms;
                }
            }
        }

        internal static void AddCacheHit()
        {
            lock (Gate)
            {
                _cacheHits++;
            }
        }

        internal static void AddWaitFrame()
        {
            lock (Gate)
            {
                _waitFrames++;
            }
        }

        private static void MaybeFlush()
        {
            long now = Stopwatch.GetTimestamp();
            double elapsedMs = (now - _windowStart) * 1000.0 / Stopwatch.Frequency;
            if (elapsedMs < ModConfig.WindowSeconds * 1000.0)
            {
                return;
            }

            bool notable = _frameMax > 20.0 || _solves > 0 || _asyncSolves > 0 || _tickMax > 4.0 || _framesSlow33 > 0;
            if (notable && _frames > 0)
            {
                ModLog.Perf(
                    $"window {_frames}帧 avg={_frameSum / _frames:F1}ms max={_frameMax:F1}ms >33ms={_framesSlow33} >100ms={_framesSlow100}" +
                    $" | coopTick n={_ticks} avg={(_ticks > 0 ? _tickSum / _ticks : 0):F2}ms max={_tickMax:F2}ms" +
                    $" | 主线程求解 n={_solves} avg={(_solves > 0 ? _solveSum / _solves : 0):F1}ms max={_solveMax:F1}ms 合计={_solveSum:F0}ms" +
                    $" | 后台求解 n={_asyncSolves} avg={(_asyncSolves > 0 ? _asyncSum / _asyncSolves : 0):F1}ms max={_asyncMax:F1}ms 合计={_asyncSum:F0}ms" +
                    $" | 缓存命中={_cacheHits} 等待帧={_waitFrames}");
            }

            Reset(now);
        }

        private static void Reset(long now)
        {
            _windowStart = now;
            _frames = 0;
            _framesSlow33 = 0;
            _framesSlow100 = 0;
            _frameSum = 0;
            _frameMax = 0;
            _ticks = 0;
            _tickSum = 0;
            _tickMax = 0;
            _solves = 0;
            _solveSum = 0;
            _solveMax = 0;
            _asyncSolves = 0;
            _asyncSum = 0;
            _asyncMax = 0;
            _cacheHits = 0;
            _waitFrames = 0;
        }
    }
}
