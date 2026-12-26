using System.Diagnostics;
using System.Reflection;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Runs;

namespace SpireAdvisorAiOnline;

[ModInitializer("Init")]
public static class ModEntry
{
	internal const string Version = "1.1.0";

	private const string HarmonyId = "SpireAdvisorAiOnline";

	/// <summary>CoopBots / SpireAdvisor 的类型可能晚于本模组加载，装不上时每隔 300ms 重试，最多这么多次。</summary>
	private const int InstallAttempts = 100;

	/// <summary>SpireAdvisor 是可选依赖，重试这么多次还没出现就当它没装。</summary>
	private const int AdvisorAttempts = 10;

	/// <summary>
	/// 同一次按键只认一次：事件和轮询两条路会在同一帧先后触发，靠这个间隔合并。
	/// 只需要跨过一帧的误差，取太长会把玩家快速连按的第二下吃掉。
	/// </summary>
	private const double ToggleDebounceMs = 150.0;

	private static int _started;

	private static int _botsDone;

	private static int _advisorDone;

	private static Harmony _harmony = null!;

	private static bool _polledDown;

	private static long _lastToggleTicks;

	public static void Init()
	{
		if (Interlocked.Exchange(ref _started, 1) != 0)
		{
			return;
		}
		try
		{
			ModConfig.Load(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? "");
			ModLog.Init();
			ModLog.Info(
				$"SpireAdvisorAiOnline {Version} init: enabled={ModConfig.Enabled} asyncSolver={ModConfig.AsyncSolver} budgetCapMs={ModConfig.SolveBudgetCapMs} "
				+ $"nodesCap={ModConfig.SolveMaxNodesCap} frameProbe={ModConfig.FrameProbe} window={ModConfig.WindowSeconds}s"
				+ $" | hideRouteLine={ModConfig.HideRouteLine} routeHint={(ModConfig.RouteHintEnabled ? "on" : "off")} hotkey={ModConfig.Hotkey}"
				+ $" rememberToggle={ModConfig.RememberToggle} showReminder={ModConfig.ShowReminder}"
				+ $" | autoplaySoloOnly={ModConfig.AutoPlaySoloOnly} winRateOnlyWithAutoPlay={ModConfig.WinRateOnlyWithAutoPlay}");
			if (!ModConfig.Enabled)
			{
				ModLog.Info("已按配置停用，未安装任何补丁。");
				return;
			}

			_harmony = new Harmony(HarmonyId);

			// 给游戏自己的类型打补丁，马上装
			if (ModConfig.FrameProbe)
			{
				Patch(typeof(NRun), "_Process", typeof(FrameProbe), nameof(FrameProbe.Postfix), new[] { typeof(double) });
			}
			Patch(typeof(NRun), "_Process", typeof(ModEntry), nameof(RunProcessPostfix), new[] { typeof(double) });
			Patch(typeof(NGame), "_Input", typeof(ModEntry), nameof(GameInputPostfix));

			// CoopBots（必需）和 SpireAdvisor（可选，只给选路推荐用）的类型在各自的程序集里
			TryInstallCrossMod();
			if (!CrossModDone)
			{
				new Thread(DeferredInstall)
				{
					IsBackground = true,
					Name = "SpireAdvisorAiOnline.install"
				}.Start();
			}

			ModLog.Info($"ready. Hotkey: {ModConfig.Hotkey} toggles the next-room hint in co-op runs.");
		}
		catch (Exception exception)
		{
			ModLog.Error("init failed: " + exception);
		}
	}

	private static bool CrossModDone
	{
		get
		{
			return Volatile.Read(ref _botsDone) != 0 && Volatile.Read(ref _advisorDone) != 0;
		}
	}

	private static void TryInstallCrossMod()
	{
		try
		{
			TryInstallCoopBots();
		}
		catch (Exception exception)
		{
			ModLog.Warn("安装 CoopBots 相关补丁失败：" + exception.Message);
		}
		try
		{
			// 返回 true 表示处理完了（装好了，或者确认装不上）
			if (AdvisorBridge.Install(_harmony))
			{
				Interlocked.Exchange(ref _advisorDone, 1);
				if (!AdvisorBridge.Ready)
				{
					ModLog.Warn("SpireAdvisor 的选路推荐不可用，原因见上面的日志；AI 队友和隐藏金色路线不受影响。");
				}
				// SpireAdvisor 在场：再给它的自动爬塔划范围。和选路推荐互不影响，所以不放进 AdvisorBridge。
				AutoPlayScope.Install(_harmony);
			}
		}
		catch (Exception exception)
		{
			ModLog.Warn("安装 SpireAdvisor 相关补丁失败：" + exception.Message);
		}
	}

	private static void DeferredInstall()
	{
		for (int attempt = 0; attempt < InstallAttempts && !CrossModDone; attempt++)
		{
			Thread.Sleep(300);
			TryInstallCrossMod();
			// SpireAdvisor 是可选依赖：没装或没启用时它的程序集根本不会出现，等几秒就够了，不用陪 CoopBots 一起等满
			if (attempt + 1 >= AdvisorAttempts && Interlocked.CompareExchange(ref _advisorDone, 1, 0) == 0)
			{
				ModLog.Info("没有找到 SpireAdvisor（没装或没启用）：选路推荐不可用，AI 队友和隐藏金色路线不受影响。");
			}
		}
		if (Volatile.Read(ref _botsDone) == 0)
		{
			ModLog.Warn("CoopBots 的类型始终没找到：后台求解和隐藏金色路线没有启用。");
		}
		if (Volatile.Read(ref _advisorDone) == 0)
		{
			ModLog.Warn("SpireAdvisor 的类型始终没找到：选路推荐不可用。");
		}
	}

	/// <summary>后台求解（见 AsyncSolver）、求解上限 / 计时、隐藏金色路线。CoopBots 的类型没加载时返回 false，等下次重试。</summary>
	private static void TryInstallCoopBots()
	{
		if (Volatile.Read(ref _botsDone) != 0)
		{
			return;
		}
		bool route = RouteOverlayPatch.Install(_harmony);
		MethodInfo? solve = FindMethod(FindType("CoopBots.Kernel.CombatSolver106Host", "CombatSolver106Host"), "SolveSeat", null);
		MethodInfo? tick = FindMethod(FindType("CoopBots.BotRuntime", "BotRuntime"), "Tick", Type.EmptyTypes);
		if (solve == null && tick == null)
		{
			if (route)
			{
				ModLog.Warn("找到 CoopBots.MapRouteOverlay，但找不到求解器和 BotRuntime.Tick：后台求解没有启用。");
				Interlocked.Exchange(ref _botsDone, 1);
			}
			return;
		}

		if (solve != null)
		{
			_harmony.Patch(solve,
				prefix: HarmonyMethodOf(typeof(SolveSeatPatch), "Prefix"),
				postfix: HarmonyMethodOf(typeof(SolveSeatPatch), "Postfix"));
			ModLog.Info($"求解上限已装到 CombatSolver106Host.SolveSeat（上限 {ModConfig.SolveBudgetCapMs}ms）。");
		}
		else
		{
			ModLog.Warn("找不到 CombatSolver106Host.SolveSeat，求解上限未安装。");
		}

		if (tick != null)
		{
			_harmony.Patch(tick,
				prefix: HarmonyMethodOf(typeof(BotTickProbe), "Prefix"),
				postfix: HarmonyMethodOf(typeof(BotTickProbe), "Postfix"));
			ModLog.Info("Tick 探针已装到 CoopBots.BotRuntime.Tick。");
		}
		else
		{
			ModLog.Warn("找不到 CoopBots.BotRuntime.Tick，Tick 探针未安装。");
		}

		// 后台求解要同时用到 SolveSeat 和 Tick，少一个都只能保持同步
		if (solve != null && tick != null)
		{
			if (ModConfig.AsyncSolver)
			{
				AsyncSolver.Install(_harmony, solve);
			}
			else
			{
				ModLog.Info("后台求解按配置关闭，机器人决策仍在主线程上同步求解。");
			}
		}
		else
		{
			ModLog.Warn("CoopBots 的内部结构和预期不一致（版本不是 0.41.0？），机器人保持原来的同步求解，出牌可能卡顿。");
		}

		Interlocked.Exchange(ref _botsDone, 1);
	}

	/// <summary>给 targetType.methodName 打一个补丁。目标缺失或绑定失败只记日志，不让其余功能跟着失效。</summary>
	private static void Patch(Type targetType, string methodName, Type patchType, string patchName, Type[]? parameters = null)
	{
		string target = targetType.FullName + "." + methodName;
		try
		{
			MethodInfo? method = AccessTools.Method(targetType, methodName, parameters);
			if (method == null)
			{
				ModLog.Warn($"补丁目标缺失：{target}；对应功能不可用。");
				return;
			}
			MethodInfo patchMethod = AccessTools.Method(patchType, patchName) ?? throw new MissingMethodException(patchType.FullName, patchName);
			_harmony.Patch(method, postfix: new HarmonyMethod(patchMethod));
			ModLog.Info($"补丁已安装：postfix {target} <- {patchType.Name}.{patchName}");
		}
		catch (Exception exception)
		{
			ModLog.Error($"补丁安装失败：{target}", exception);
		}
	}

	private static HarmonyMethod HarmonyMethodOf(Type type, string methodName)
	{
		MethodInfo method = type.GetMethod(methodName, BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
			?? throw new MissingMethodException(type.FullName, methodName);
		return new HarmonyMethod(method);
	}

	private static MethodInfo? FindMethod(Type? type, string name, Type[]? parameters)
	{
		if (type == null)
		{
			return null;
		}
		try
		{
			return parameters == null ? AccessTools.Method(type, name) : AccessTools.Method(type, name, parameters);
		}
		catch
		{
			return null;
		}
	}

	private static Type? FindType(string fullName, string shortName)
	{
		Type? type = AccessTools.TypeByName(fullName);
		if (type != null)
		{
			return type;
		}
		foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
		{
			try
			{
				Type? byFullName = assembly.GetType(fullName, false);
				if (byFullName != null)
				{
					return byFullName;
				}
				foreach (Type candidate in assembly.GetTypes())
				{
					if (candidate.Name == shortName)
					{
						return candidate;
					}
				}
			}
			catch
			{
				// 忽略无法反射的程序集
			}
		}
		return null;
	}

	private static void RunProcessPostfix(double delta)
	{
		try
		{
			ToastUi.Tick();
			PollHotkey();
			UpdateReminder();
		}
		catch (Exception exception)
		{
			// 每帧都会走到这里，同一种错误只记一次
			ModLog.ErrorOnce("frame-tick", "Frame tick failed.", exception);
		}
	}

	/// <summary>
	/// 切换键的主路径：游戏的输入事件。按键被别的界面或模组提前吃掉时这条收不到，所以另有 <see cref="PollHotkey"/> 兜底。
	/// </summary>
	private static void GameInputPostfix(InputEvent inputEvent)
	{
		try
		{
			if (inputEvent is not InputEventKey { Pressed: true, Echo: false, Keycode: var keycode, PhysicalKeycode: var physical, CtrlPressed: var ctrl, AltPressed: var alt, ShiftPressed: var shift }
				|| (keycode != ModConfig.Hotkey && physical != ModConfig.Hotkey) || ctrl || alt || shift)
			{
				return;
			}
			if (ToggleFromKey())
			{
				NGame.Instance?.GetViewport().SetInputAsHandled();
			}
		}
		catch (Exception exception)
		{
			ModLog.ErrorOnce("hotkey", "Hotkey handling failed.", exception);
		}
	}

	/// <summary>兜底路径：像 SpireAdvisor 的热键那样每帧问一次按键状态，认"刚按下"的那一帧。</summary>
	private static void PollHotkey()
	{
		bool down;
		try
		{
			down = Input.IsKeyPressed(ModConfig.Hotkey) && !Input.IsKeyPressed(Key.Ctrl) && !Input.IsKeyPressed(Key.Alt) && !Input.IsKeyPressed(Key.Shift);
		}
		catch
		{
			return;
		}
		bool rising = down && !_polledDown;
		_polledDown = down;
		if (rising)
		{
			ToggleFromKey();
		}
	}

	/// <returns>true 表示这次按键归本模组处理（在对局里按下的），调用方据此把按键标记为已处理。</returns>
	private static bool ToggleFromKey()
	{
		long now = Stopwatch.GetTimestamp();
		if ((now - _lastToggleTicks) * 1000.0 / Stopwatch.Frequency < ToggleDebounceMs)
		{
			return true;
		}
		_lastToggleTicks = now;
		if (!ModConfig.Enabled)
		{
			return false;
		}
		bool inRun = RunManager.Instance?.IsInProgress == true;
		if (!HintState.InCoopHostRun())
		{
			if (inRun)
			{
				ToastUi.Show("选路推荐只在联机对局（你是房主）里可用");
				ModLog.Info("按下了切换键，但当前不是联机房主局，开关没有变化。");
			}
			return inRun;
		}
		ModConfig.RouteHintEnabled = !ModConfig.RouteHintEnabled;
		if (ModConfig.RememberToggle)
		{
			ModConfig.Save();
		}
		ModLog.Info("选路推荐开关 -> " + (ModConfig.RouteHintEnabled ? "开" : "关"));
		ToastUi.Show(ModConfig.RouteHintEnabled ? "选路推荐：开" : "选路推荐：关");
		return true;
	}

	/// <summary>地图上常驻的那一行：关着时告诉你怎么开，开了但还没出框时告诉你它在等什么。</summary>
	private static void UpdateReminder()
	{
		try
		{
			if (!ModConfig.ShowReminder || !ModConfig.Enabled || !HintState.InCoopHostRun() || !HintState.OnMap)
			{
				ToastUi.ShowReminder(null);
				return;
			}
			if (!ModConfig.RouteHintEnabled)
			{
				ToastUi.ShowReminder("选路推荐：关 · 按 " + ModConfig.Hotkey + " 打开");
			}
			else if (!AdvisorBridge.Ready)
			{
				ToastUi.ShowReminder("选路推荐：开 · 不可用（需要 SpireAdvisor 1.7.4，详见 SpireAdvisorAiOnline.log）");
			}
			else if (!AdvisorBridge.BoxShown)
			{
				ToastUi.ShowReminder("选路推荐：开 · 正在等 SpireAdvisor 的结果…");
			}
			else
			{
				ToastUi.ShowReminder(null);
			}
		}
		catch (Exception exception)
		{
			ModLog.ErrorOnce("map-reminder", "Map reminder failed.", exception);
		}
	}
}
