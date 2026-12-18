using Godot;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Runs;

namespace SpireAdvisorAiOnline;

internal static class HintState
{
	/// <summary>现在是不是"房主 + 队友"的联机对局（包括 AI 队友）。</summary>
	internal static bool InCoopHostRun()
	{
		try
		{
			RunManager? manager = RunManager.Instance;
			if (manager == null || !manager.IsInProgress)
			{
				return false;
			}
			INetGameService? service = manager.NetService;
			if (service == null || service.Type != NetGameType.Host)
			{
				return false;
			}
			RunState? state = manager.DebugOnlyGetState();
			return state != null && state.Players.Count > 1;
		}
		catch
		{
			return false;
		}
	}

	/// <summary>地图是否正开着并且可以选路（SpireAdvisor 只在这时才会给出选路决策）。</summary>
	internal static bool OnMap
	{
		get
		{
			try
			{
				NMapScreen? map = NMapScreen.Instance;
				return map != null && GodotObject.IsInstanceValid(map) && map.IsOpen && map.IsTravelEnabled;
			}
			catch
			{
				return false;
			}
		}
	}

	/// <summary>是否放行 SpireAdvisor 的扫描：开关打开、在联机房主局、补丁已就绪。</summary>
	internal static bool LiftGuard
	{
		get
		{
			return ModConfig.Enabled && ModConfig.RouteHintEnabled && AdvisorBridge.Ready && InCoopHostRun();
		}
	}
}
