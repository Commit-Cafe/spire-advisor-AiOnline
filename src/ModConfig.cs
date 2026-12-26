using System.Text.Json;
using Godot;

namespace SpireAdvisorAiOnline;

/// <summary>模组配置文件（SpireAdvisorAiOnline.json，和 dll 放在同一个目录）。</summary>
internal static class ModConfig
{
	/// <summary>整个模组的总开关。</summary>
	internal static bool Enabled = true;

	// ---------- AI 队友 ----------

	/// <summary>把 CoopBots 的战斗搜索放到后台线程，主线程只生成快照。出牌不再卡画面。</summary>
	internal static bool AsyncSolver = true;

	/// <summary>单次搜索的时间上限（毫秒）。CoopBots 内部有 250 的下限，填得更小也按 250 算。</summary>
	internal static int SolveBudgetCapMs = 250;

	/// <summary>单次搜索的节点上限，0 表示不限（CoopBots 原值 1200）。</summary>
	internal static int SolveMaxNodesCap = 0;

	/// <summary>统计帧时间，出现卡顿或求解时往日志里写一行。</summary>
	internal static bool FrameProbe = true;

	/// <summary>性能统计的窗口（秒）。</summary>
	internal static int WindowSeconds = 5;

	// ---------- 地图 ----------

	/// <summary>隐藏 CoopBots 在地图上画的金色路线。</summary>
	internal static bool HideRouteLine = true;

	/// <summary>"下一个房间推荐"的开关状态。默认关闭。</summary>
	internal static bool RouteHintEnabled;

	/// <summary>为 true 时，游戏里切换开关的结果写回配置文件，下次启动沿用；为 false 时每次启动都是关闭。</summary>
	internal static bool RememberToggle = true;

	/// <summary>联机地图上常驻一行提示：关闭时告诉你怎么打开，打开后在等推理结果时显示状态。</summary>
	internal static bool ShowReminder = true;

	/// <summary>游戏里切换"下一个房间推荐"的按键。</summary>
	internal static Key Hotkey = Key.F4;

	// ---------- SpireAdvisor 的自动爬塔（单人局） ----------

	/// <summary>SpireAdvisor 的自动爬塔只在单人局内有效：联机对局、大厅、主菜单里打不开，离开打开它的那一局后自动关闭。</summary>
	internal static bool AutoPlaySoloOnly = true;

	/// <summary>SpireAdvisor 的顶栏"胜率"只在自动爬塔接手时显示；为 false 时沿用它自己的开关（show_topbar_winrate）。</summary>
	internal static bool WinRateOnlyWithAutoPlay = true;

	private static readonly Dictionary<string, JsonElement> Values = new Dictionary<string, JsonElement>();

	private static string? _path;

	private static readonly object Gate = new object();

	internal static void Load(string directory)
	{
		_path = Path.Combine(directory, "SpireAdvisorAiOnline.json");
		try
		{
			if (File.Exists(_path))
			{
				using JsonDocument document = JsonDocument.Parse(File.ReadAllText(_path));
				foreach (JsonProperty property in document.RootElement.EnumerateObject())
				{
					Values[property.Name] = property.Value.Clone();
				}
			}
			else
			{
				ModLog.Warn("config file not found, using defaults: " + _path);
			}
			Enabled = Bool("enabled", Enabled);
			AsyncSolver = Bool("async_solver", AsyncSolver);
			SolveBudgetCapMs = Int("solve_budget_cap_ms", SolveBudgetCapMs);
			SolveMaxNodesCap = Int("solve_max_nodes_cap", SolveMaxNodesCap);
			FrameProbe = Bool("frame_probe", FrameProbe);
			WindowSeconds = Math.Clamp(Int("window_seconds", WindowSeconds), 1, 120);
			HideRouteLine = Bool("hide_route_line", HideRouteLine);
			RememberToggle = Bool("remember_toggle", RememberToggle);
			RouteHintEnabled = RememberToggle && Bool("route_hint_enabled", false);
			ShowReminder = Bool("show_reminder", ShowReminder);
			Hotkey = ParseKey(Text("hotkey"), Hotkey);
			AutoPlaySoloOnly = Bool("autoplay_solo_only", AutoPlaySoloOnly);
			WinRateOnlyWithAutoPlay = Bool("winrate_only_with_autoplay", WinRateOnlyWithAutoPlay);
		}
		catch (Exception exception)
		{
			ModLog.Warn("config load failed, using defaults: " + exception.Message);
		}
	}

	/// <summary>把游戏里改过的开关状态写回文件。其它键原样保留。</summary>
	internal static void Save()
	{
		if (_path == null)
		{
			return;
		}
		lock (Gate)
		{
			try
			{
				Values["route_hint_enabled"] = JsonSerializer.SerializeToElement(RouteHintEnabled);
				File.WriteAllText(_path, JsonSerializer.Serialize(Values, new JsonSerializerOptions { WriteIndented = true }));
			}
			catch (Exception exception)
			{
				ModLog.Warn("config save failed: " + exception.Message);
			}
		}
	}

	private static JsonElement? Value(string name)
	{
		return Values.TryGetValue(name, out JsonElement element) ? element : null;
	}

	private static bool Bool(string name, bool fallback)
	{
		JsonElement? element = Value(name);
		return element is { ValueKind: JsonValueKind.True } ? true : (element is { ValueKind: JsonValueKind.False } ? false : fallback);
	}

	private static int Int(string name, int fallback)
	{
		return Value(name) is { ValueKind: JsonValueKind.Number } element && element.TryGetInt32(out int result) ? result : fallback;
	}

	private static string Text(string name)
	{
		return Value(name) is { ValueKind: JsonValueKind.String } element ? element.GetString() ?? "" : "";
	}

	private static Key ParseKey(string name, Key fallback)
	{
		return Enum.TryParse<Key>(name, ignoreCase: true, out Key key) ? key : fallback;
	}
}
