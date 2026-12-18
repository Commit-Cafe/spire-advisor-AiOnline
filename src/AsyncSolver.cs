#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Runs;

namespace SpireAdvisorAiOnline
{
    /// <summary>
    /// 把 CoopBots 的 cs106 搜索从主线程挪到后台线程。
    ///
    /// CoopBots 每次决策都在主线程上同步调用 CombatSolver106Host.SolveSeat（生成快照 + 搜索），
    /// 每个席位几十到几百毫秒，这段时间画面完全冻结。这里拆成两步：
    ///   1. 挂 CoopBots.BotRuntime.Tick 的前缀。轮到机器人决策时先不让 CoopBots 跑，而是在主线程上生成快照
    ///      （CombatSolver106Host.BuildSolveInputs，读游戏状态必须在主线程；一帧只做一个座位，摊开开销），
    ///      把"搜索"（HotSearchCoordinator.Solve，只读快照、每次调用自建全部状态）扔到线程池，每个座位一个任务；
    ///   2. 快照和搜索在跑的那几帧跳过 CoopBots 的 Tick，机器人原地等待；
    ///   3. 搜索完成后放行 CoopBots。它照常调用 SolveSeat，由前缀把缓存好的结果直接还给它——
    ///      后续逻辑（ResolveFirstAction、校验、出牌）一行没变。
    /// 缓存按"局面"作废：任一动作结算、回合数、手牌、血量有变化都算新局面。局面不变时 CoopBots 重复来问也直接拿缓存，
    /// 所以你思考的时候机器人不会再每两秒重算一次。任何一步出错都自动退回原来的同步求解。
    /// </summary>
    internal static class AsyncSolver
    {
        private const double JobTimeoutMs = 5000.0;
        private const int WarmUpAttemptLimit = 600;

        private readonly struct Key : IEquatable<Key>
        {
            public readonly long Settled;
            public readonly int Round;
            public readonly int Stamp;

            public Key(long settled, int round, int stamp)
            {
                Settled = settled;
                Round = round;
                Stamp = stamp;
            }

            public bool Equals(Key other) => Settled == other.Settled && Round == other.Round && Stamp == other.Stamp;
            public override bool Equals(object? obj) => obj is Key key && Equals(key);
            public override int GetHashCode() => HashCode.Combine(Settled, Round, Stamp);
        }

        private sealed class Cached
        {
            public Key Key;
            public object? Result;
        }

        private sealed class SeatWork
        {
            public Player Player = null!;
            public object? Root;
            public object? Names;
            public object? Damage;
            public object? Policy;
            public bool CaptureFailed;
            public object? Result;
            public double SearchMs;
            public Exception? Error;
        }

        private sealed class Job
        {
            public Key Key;
            public List<SeatWork> Seats = new();
            // 快照在主线程上一帧做一个座位，把一次决策的主线程开销摊到几帧里
            public int Captured;
            public double CaptureMs;
            // 搜索阶段：每个座位一个线程池任务，全部结束才算完成
            public bool Searching;
            public int SearchCount;
            public int Finished;
            public long StartedMs;
            public bool Completed => Searching && Volatile.Read(ref Finished) >= SearchCount;
        }

        private static bool _installed;

        // 运行中遇到意外异常后置 true，本次游戏进程内不再接管，CoopBots 保持原来的同步求解
        private static bool _broken;

        private static MethodInfo? _drives;
        private static MethodInfo? _buildInputs;
        private static MethodInfo? _ensureLogger;
        private static MethodInfo? _solve;

        private static ActionExecutor? _hookedExecutor;
        private static long _settled;
        private static readonly Dictionary<ulong, bool> DrivenCache = new();
        private static readonly Dictionary<ulong, Cached> Cache = new();
        private static CombatState? _combat;
        private static CombatState? _refusedCombat;
        private static Job? _job;
        private static bool _serving;
        private static bool _warmedUp;
        private static int _warmUpAttempts;
        private static int _jobsLogged;

        /// <summary>装补丁。任何一步解析不到都返回 false，CoopBots 保持原来的同步求解。</summary>
        public static bool Install(Harmony harmony, MethodInfo solveSeat)
        {
            try
            {
                Type? autoPilot = AccessTools.TypeByName("CoopBots.AutoPilot");
                _drives = autoPilot == null ? null : AccessTools.Method(autoPilot, "Drives", new[] { typeof(ulong) });
                Type host = solveSeat.DeclaringType ?? throw new InvalidOperationException("SolveSeat has no declaring type.");
                _buildInputs = AccessTools.Method(host, "BuildSolveInputs") ?? throw new MissingMethodException(host.FullName, "BuildSolveInputs");
                _ensureLogger = AccessTools.Method(host, "EnsureLogger");
                if (_drives == null)
                {
                    throw new MissingMethodException("CoopBots.AutoPilot", "Drives(ulong)");
                }

                // BuildSolveInputs 返回 (Root, Names, Damage, Policy) 四元组；HotSearchCoordinator 和 Policy 在同一个程序集里
                Type tuple = _buildInputs.ReturnType;
                Type[] args = tuple.GetGenericArguments();
                Type coordinator = SafeGetTypes(args[3].Assembly).FirstOrDefault(t => t.Name == "HotSearchCoordinator")
                    ?? throw new MissingMemberException(args[3].Assembly.GetName().Name, "HotSearchCoordinator");
                // Solve(root, names, damage, policy, token, progressCallback, resultCallback)：后两个回调可以不传，
                // 所以只认"静态、名字是 Solve、第一个参数是快照"
                _solve = coordinator.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                    .FirstOrDefault(m => m.Name == "Solve" && m.GetParameters().Length >= 5 && m.GetParameters()[0].ParameterType == args[0])
                    ?? throw new MissingMethodException(coordinator.FullName, "Solve");

                MethodInfo tick = AccessTools.Method(AccessTools.TypeByName("CoopBots.BotRuntime"), "Tick", Type.EmptyTypes)
                    ?? throw new MissingMethodException("CoopBots.BotRuntime", "Tick()");
                MethodInfo gate = typeof(AsyncSolver).GetMethod(nameof(TickPrefix), BindingFlags.Static | BindingFlags.NonPublic)!;
                MethodInfo serve = typeof(AsyncSolver).GetMethod(nameof(ServeCached), BindingFlags.Static | BindingFlags.NonPublic)!.MakeGenericMethod(solveSeat.ReturnType);

                harmony.Patch(tick, prefix: new HarmonyMethod(gate) { priority = Priority.First });
                harmony.Patch(solveSeat, prefix: new HarmonyMethod(serve) { priority = Priority.First });
                _installed = true;
                ModLog.Info("后台求解已启用：CoopBots 的搜索改在线程池里跑，主线程只生成快照（搜索入口 " + coordinator.FullName + ".Solve）。");
                return true;
            }
            catch (Exception e)
            {
                _installed = false;
                ModLog.Warn("后台求解未启用，机器人决策仍在主线程上同步求解：" + e.GetType().Name + ": " + e.Message);
                return false;
            }
        }

        // ---- 每帧：CoopBots.BotRuntime.Tick 的前缀。返回 false = 这一帧不让 CoopBots 跑 ----

        private static bool TickPrefix()
        {
            try
            {
                if (!_installed || _broken || !ModConfig.AsyncSolver)
                {
                    return true;
                }
                return Gate();
            }
            catch (Exception e)
            {
                _broken = true;
                _job = null;
                _serving = false;
                ModLog.Error("后台求解出错，本次游戏内已退回同步求解：" + e);
                return true;
            }
        }

        private static bool Gate()
        {
            _serving = false;
            RunManager? manager = RunManager.Instance;
            if (manager == null || !manager.IsInProgress || manager.NetService == null || !manager.NetService.IsConnected)
            {
                LeaveCombat();
                return true;
            }
            CombatManager? combatManager = CombatManager.Instance;
            if (combatManager == null || !combatManager.IsInProgress || combatManager.IsEnding)
            {
                LeaveCombat();
                return true;
            }
            RunState? state = manager.DebugOnlyGetState();
            if (state == null || state.Players.Count == 0)
            {
                return true;
            }
            CombatState? combat = state.Players[0].Creature?.CombatState as CombatState;
            if (combat == null)
            {
                LeaveCombat();
                return true;
            }
            if (!ReferenceEquals(_combat, combat))
            {
                _combat = combat;
                Cache.Clear();
                DrivenCache.Clear();
                _refusedCombat = null;
                _job = null;
                _jobsLogged = 0;
            }
            // 第一次生成快照要把一大片代码即时编译掉（实测约 250ms）。所以战斗一开始就做一次丢掉：这一下落在开场动画里，
            // 而不是落在机器人第一次决策、你正在出牌的时候。放在"队列是否空闲"之前，因为开场动画本身就是一个在执行的动作
            if (!_warmedUp)
            {
                WarmUp(state, combat);
            }
            HookExecutor(manager.ActionExecutor);
            ActionExecutor? executor = manager.ActionExecutor;
            // 和 CoopBots 自己的判断一致：有动作在排队或执行时它本来就不会决策
            if (executor == null || executor.CurrentlyRunningAction != null || manager.ActionQueueSet == null || !manager.ActionQueueSet.IsEmpty)
            {
                return true;
            }
            if (combatManager.IsPaused || manager.ActionQueueSynchronizer?.CombatState != ActionSynchronizerCombatState.PlayPhase)
            {
                return true;
            }
            List<Player> seats = new();
            for (int i = 0; i < state.Players.Count; i++)
            {
                Player player = state.Players[i];
                if (IsDriven(player.NetId) && player.PlayerCombatState?.Hand?.Cards != null)
                {
                    seats.Add(player);
                }
            }
            if (seats.Count == 0)
            {
                return true;
            }
            if (ReferenceEquals(_refusedCombat, combat))
            {
                return true;
            }
            Key key = ComputeKey(seats, combat);
            Job? job = _job;
            if (job != null && !job.Key.Equals(key))
            {
                // 局面变了：这份半路的结果没用了。后台还在跑的搜索让它自己跑完丢掉，不碰任何共享状态
                _job = null;
                job = null;
            }
            if (job != null && !job.Searching)
            {
                // 这一帧再给一个座位做快照
                CaptureOne(job, combat);
                if (job.Captured >= job.Seats.Count)
                {
                    StartSearch(job);
                }
                PerfMetrics.AddWaitFrame();
                return false;
            }
            if (job != null && !job.Completed)
            {
                // 保险：后台搜索卡死不返回时不能让机器人永远等下去。单次预算最多 250ms，5 秒还没完就是出事了
                if (ElapsedMs(job.StartedMs) > JobTimeoutMs)
                {
                    _job = null;
                    _broken = true;
                    ModLog.Error("后台求解超过 " + JobTimeoutMs + "ms 没有返回，本次游戏内已退回同步求解。");
                    return true;
                }
                PerfMetrics.AddWaitFrame();
                return false;
            }
            if (job != null)
            {
                Harvest(job);
                _job = null;
            }
            bool ready = true;
            foreach (Player seat in seats)
            {
                if (!Cache.TryGetValue(seat.NetId, out Cached? cached) || !cached.Key.Equals(key))
                {
                    ready = false;
                    break;
                }
            }
            if (ready)
            {
                // 当前局面的结果都在缓存里：放行，SolveSeat 的前缀会把结果还给 CoopBots
                _serving = true;
                return true;
            }
            // 新局面：这一帧先做第一个座位的快照，其余的接下来每帧一个
            Job started = new Job { Key = key };
            foreach (Player seat in seats)
            {
                started.Seats.Add(new SeatWork { Player = seat });
            }
            _job = started;
            CaptureOne(started, combat);
            if (started.Captured >= started.Seats.Count)
            {
                StartSearch(started);
            }
            PerfMetrics.AddWaitFrame();
            return false;
        }

        // ---- 主线程：生成快照（一帧一个座位），全部好了再把搜索扔到线程池 ----

        // 和 SolveSeat 前缀里的上限保持一致：预算 1000→上限，节点 1200→上限，束宽 8
        private static int BudgetMs => ModConfig.SolveBudgetCapMs > 0 ? Math.Min(1000, ModConfig.SolveBudgetCapMs) : 1000;

        private static int Nodes => ModConfig.SolveMaxNodesCap > 0 ? Math.Min(1200, ModConfig.SolveMaxNodesCap) : 1200;

        private static void WarmUp(RunState state, CombatState combat)
        {
            // 开场时战斗状态可能还没建完，快照会失败；那就下一帧再试。试够次数就放弃，不影响后面的正常流程
            if (++_warmUpAttempts > WarmUpAttemptLimit)
            {
                _warmedUp = true;
            }
            Player? seat = null;
            for (int i = 0; i < state.Players.Count && seat == null; i++)
            {
                if (IsDriven(state.Players[i].NetId) && state.Players[i].PlayerCombatState != null)
                {
                    seat = state.Players[i];
                }
            }
            if (seat == null)
            {
                return;
            }
            long started = Stopwatch.GetTimestamp();
            try
            {
                _ensureLogger?.Invoke(null, null);
                _buildInputs!.Invoke(null, new object?[] { combat, seat, BudgetMs, 8, Nodes, null, null });
                _warmedUp = true;
                ModLog.Info(string.Format("后台求解预热完成：第 {0} 次尝试成功，快照 {1:F1}ms。", _warmUpAttempts, ElapsedMs(started)));
            }
            catch (Exception e)
            {
                if (_warmUpAttempts == 1)
                {
                    ModLog.Info("后台求解预热：开场时战斗状态还没建好（" + e.GetBaseException().GetType().Name + "），下一帧再试。");
                }
            }
        }

        private static void CaptureOne(Job job, CombatState combat)
        {
            SeatWork work = job.Seats[job.Captured];
            long started = Stopwatch.GetTimestamp();
            try
            {
                _ensureLogger?.Invoke(null, null);
                object tuple = _buildInputs!.Invoke(null, new object?[] { combat, work.Player, BudgetMs, 8, Nodes, null, null })
                    ?? throw new InvalidOperationException("BuildSolveInputs returned null.");
                Type tupleType = tuple.GetType();
                work.Root = TupleField(tupleType, "Root", "Item1").GetValue(tuple);
                work.Names = TupleField(tupleType, "Names", "Item2").GetValue(tuple);
                work.Damage = TupleField(tupleType, "Damage", "Item3").GetValue(tuple);
                work.Policy = TupleField(tupleType, "Policy", "Item4").GetValue(tuple);
            }
            catch (Exception e)
            {
                work.CaptureFailed = true;
                work.Error = e;
            }
            finally
            {
                job.Captured++;
                job.CaptureMs += ElapsedMs(started);
            }
        }

        private static void StartSearch(Job job)
        {
            job.Searching = true;
            job.StartedMs = Stopwatch.GetTimestamp();
            job.Finished = 0;
            job.SearchCount = 0;
            if (job.Seats.All(w => w.CaptureFailed))
            {
                // 快照这一步就全失败了：一个任务都不开，Harvest 会把本场标记为不再尝试
                return;
            }
            foreach (SeatWork work in job.Seats)
            {
                if (work.CaptureFailed)
                {
                    continue;
                }
                job.SearchCount++;
                SeatWork captured = work;
                Task.Run(() => SearchSeat(job, captured));
            }
        }

        // ---- 线程池：只读快照上的搜索，每个座位一个任务，互不共享状态 ----

        private static void SearchSeat(Job job, SeatWork work)
        {
            long started = Stopwatch.GetTimestamp();
            try
            {
                ParameterInfo[] parameters = _solve!.GetParameters();
                object?[] call = new object?[parameters.Length];
                call[0] = work.Root;
                call[1] = work.Names;
                call[2] = work.Damage;
                call[3] = work.Policy;
                call[4] = parameters[4].ParameterType == typeof(CancellationToken) ? CancellationToken.None : null;
                work.Result = _solve.Invoke(null, call);
            }
            catch (Exception e)
            {
                work.Error = e;
            }
            finally
            {
                work.SearchMs = ElapsedMs(started);
                Interlocked.Increment(ref job.Finished);
            }
        }

        private static void Harvest(Job job)
        {
            bool any = false;
            foreach (SeatWork work in job.Seats)
            {
                Cache[work.Player.NetId] = new Cached { Key = job.Key, Result = work.Result };
                if (work.Result != null)
                {
                    any = true;
                    PerfMetrics.AddAsyncSolve(work.SearchMs);
                }
                else if (work.Error != null)
                {
                    Exception baseError = work.Error.GetBaseException();
                    ModLog.Warn("后台求解：座位 " + work.Player.NetId + " 失败（" + baseError.GetType().Name + ": " + baseError.Message + "）。");
                }
            }
            if (!any)
            {
                // 快照或搜索全失败（多半是战斗里有模组内容，求解器只认原版）：本场不再尝试，交给 CoopBots 自己处理
                _refusedCombat = _combat;
                ModLog.Warn("后台求解：这场战斗所有座位都拿不到结果，本场改回 CoopBots 原来的方式。");
                return;
            }
            if (_jobsLogged < 5)
            {
                _jobsLogged++;
                ModLog.Info(string.Format("后台求解完成：{0} 个座位，快照 {1:F1}ms，搜索 {2} ms。",
                    job.Seats.Count, job.CaptureMs, string.Join("/", job.Seats.Select(w => w.CaptureFailed ? "跳过" : w.SearchMs.ToString("F1")))));
            }
        }

        // ---- SolveSeat 的前缀：把缓存的结果直接还给 CoopBots ----

        private static bool ServeCached<T>(ref T __result, Player seat)
        {
            // 只有本帧的门控确认"当前局面的结果都在缓存里"才接管；其余情况一律走原方法（同步求解）
            if (!_serving || seat == null)
            {
                return true;
            }
            if (Cache.TryGetValue(seat.NetId, out Cached? cached) && cached.Result is T typed)
            {
                __result = typed;
                PerfMetrics.AddCacheHit();
                return false;
            }
            return true;
        }

        // ---- 局面标识：动作结算数 + 回合数 + 机器人手牌/能量/血量 + 全场血量格挡 ----

        private static Key ComputeKey(List<Player> seats, CombatState combat)
        {
            int stamp = 17;
            unchecked
            {
                foreach (Player player in seats)
                {
                    PlayerCombatState pcs = player.PlayerCombatState!;
                    stamp = stamp * 31 + pcs.TurnNumber;
                    stamp = stamp * 31 + pcs.Energy;
                    IReadOnlyList<CardModel> cards = pcs.Hand.Cards;
                    stamp = stamp * 31 + cards.Count;
                    foreach (CardModel card in cards)
                    {
                        stamp = stamp * 31 + RuntimeHelpers.GetHashCode(card);
                    }
                    stamp = stamp * 31 + player.Creature.CurrentHp;
                    stamp = stamp * 31 + player.Creature.Block;
                }
                IReadOnlyList<Creature> creatures = combat.Creatures;
                for (int i = 0; i < creatures.Count; i++)
                {
                    stamp = stamp * 31 + creatures[i].CurrentHp;
                    stamp = stamp * 31 + creatures[i].Block;
                }
            }
            return new Key(_settled, combat.RoundNumber, stamp);
        }

        private static bool IsDriven(ulong netId)
        {
            if (!DrivenCache.TryGetValue(netId, out bool driven))
            {
                try
                {
                    driven = _drives!.Invoke(null, new object[] { netId }) is bool flag && flag;
                }
                catch (Exception)
                {
                    driven = false;
                }
                DrivenCache[netId] = driven;
            }
            return driven;
        }

        private static void HookExecutor(ActionExecutor? executor)
        {
            if (ReferenceEquals(executor, _hookedExecutor))
            {
                return;
            }
            if (_hookedExecutor != null)
            {
                try
                {
                    _hookedExecutor.JustBeforeActionFinishedExecuting -= OnActionSettled;
                }
                catch (Exception)
                {
                    // 旧执行器已经不可用，忽略
                }
            }
            _hookedExecutor = executor;
            _settled = 0;
            if (executor != null)
            {
                executor.JustBeforeActionFinishedExecuting += OnActionSettled;
            }
        }

        private static void OnActionSettled(GameAction action)
        {
            _settled++;
        }

        private static void LeaveCombat()
        {
            _combat = null;
            _refusedCombat = null;
            _job = null;
            Cache.Clear();
        }

        private static FieldInfo TupleField(Type tupleType, string name, string fallback)
        {
            return tupleType.GetField(name) ?? tupleType.GetField(fallback) ?? throw new MissingFieldException(tupleType.FullName, name);
        }

        private static double ElapsedMs(long start)
        {
            return (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency;
        }

        private static Type[] SafeGetTypes(Assembly assembly)
        {
            try
            {
                return assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException e)
            {
                return e.Types.Where(t => t != null).ToArray()!;
            }
        }
    }
}
