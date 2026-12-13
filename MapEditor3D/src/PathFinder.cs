using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Godot;

namespace MapEditor3D;

/// <summary>寻路代价参数，对应 pathfinding/path_cost.json。</summary>
public sealed class PathCostConfig
{
	/// <summary>平地代价，下标为目标格高度等级 0~6。</summary>
	[JsonPropertyName("plain_by_height")]
	public float[] PlainByHeight { get; set; } = { 1f, 1f, 1f, 1f, 1f, 1f, 1f };

	[JsonPropertyName("terrain_multiplier")]
	public Dictionary<string, float> TerrainMultiplier { get; set; } = new()
	{
		["mountain"] = 2.5f,
		["water"] = 3.0f,
	};

	[JsonPropertyName("blocked_terrain")]
	public List<string> BlockedTerrain { get; set; } = new() { "ocean", "plateau", "impassable" };

	[JsonPropertyName("uphill_k")]
	public float UphillK { get; set; } = 2.0f;

	[JsonPropertyName("downhill_k")]
	public float DownhillK { get; set; } = 0.15f;

	[JsonPropertyName("downhill_min")]
	public float DownhillMin { get; set; } = 0.4f;

	[JsonPropertyName("altitude_k")]
	public float AltitudeK { get; set; } = 0.2f;

	[JsonPropertyName("diagonal_cost")]
	public float DiagonalCost { get; set; } = 1.41421356f;

	/// <summary>从陆地进入水域时额外增加的代价。</summary>
	[JsonPropertyName("enter_water_extra")]
	public float EnterWaterExtra { get; set; } = 2.0f;

	/// <summary>从水域离开到陆地时额外增加的代价。</summary>
	[JsonPropertyName("leave_water_extra")]
	public float LeaveWaterExtra { get; set; } = 1.0f;
}

/// <summary>
/// 寻路（A*，8 方向）。规则见 游戏基础框架.md 第二章“寻路”。
/// 代价参数从 pathfinding/path_cost.json 读取，文件修改后下次寻路自动重新载入。
/// 格子索引 = lat * Width + x。
/// </summary>
public static class PathFinder
{
	/// <summary>代价参数文件的绝对路径（由编辑器启动时设置）。</summary>
	public static string ConfigPath { get; set; } = "";

	public static PathCostConfig Config { get; private set; } = new PathCostConfig();

	private static DateTime _configStamp = DateTime.MinValue;
	private static float[] _terrainMul = new float[6];
	private static float[] _plainByHeight = new float[7];
	private static bool[] _blocked = new bool[6];
	private static float _diag = 1.41421356f;
	private static float _enterWaterExtra;
	private static float _leaveWaterExtra;
	private const byte WaterCode = 2;
	private static float _minFactor = 0.4f;

	private static readonly Dictionary<string, int> TerrainCode = new()
	{
		["plain"] = 0,
		["mountain"] = 1,
		["water"] = 2,
		["ocean"] = 3,
		["plateau"] = 4,
		["impassable"] = 5,
	};

	/// <summary>若配置文件有改动则重新载入；文件缺失时使用内置默认值。</summary>
	public static void ReloadIfChanged()
	{
		if (string.IsNullOrEmpty(ConfigPath))
		{
			if (_configStamp == DateTime.MinValue)
				Apply(new PathCostConfig());
			return;
		}

		DateTime stamp = File.Exists(ConfigPath) ? File.GetLastWriteTimeUtc(ConfigPath) : DateTime.MinValue;
		if (stamp == _configStamp)
			return;
		_configStamp = stamp;

		PathCostConfig cfg = new PathCostConfig();
		if (stamp != DateTime.MinValue)
		{
			try
			{
				cfg = JsonSerializer.Deserialize<PathCostConfig>(File.ReadAllText(ConfigPath)) ?? new PathCostConfig();
			}
			catch (Exception ex)
			{
				GD.PushWarning("寻路参数文件读取失败，使用默认值：" + ex.Message);
				cfg = new PathCostConfig();
			}
		}
		Apply(cfg);
	}

	private static void Apply(PathCostConfig cfg)
	{
		Config = cfg;
		_terrainMul = new float[6];
		_blocked = new bool[6];
		for (int i = 0; i < 6; i++)
			_terrainMul[i] = 1f;

		foreach (var kv in cfg.TerrainMultiplier)
			if (TerrainCode.TryGetValue(kv.Key, out int code))
				_terrainMul[code] = kv.Value;
		foreach (string name in cfg.BlockedTerrain)
			if (TerrainCode.TryGetValue(name, out int code))
				_blocked[code] = true;

		_diag = cfg.DiagonalCost;
		_enterWaterExtra = cfg.EnterWaterExtra;
		_leaveWaterExtra = cfg.LeaveWaterExtra;

		_plainByHeight = new float[7];
		for (int i = 0; i < 7; i++)
			_plainByHeight[i] = cfg.PlainByHeight != null && i < cfg.PlainByHeight.Length ? cfg.PlainByHeight[i] : 1f;

		// 启发函数的每单位距离下界：取所有可通行地形倍率、下坡下限、海拔下限（1）中的最小值
		float min = Math.Min(1f, cfg.DownhillMin);
		for (int i = 0; i < 6; i++)
			if (!_blocked[i] && i != 0)
				min = Math.Min(min, _terrainMul[i]);
		foreach (float p in _plainByHeight)
			min = Math.Min(min, p);
		_minFactor = min;
	}

	public static bool IsBlocked(byte terrain) => _blocked[Math.Min((int)terrain, 5)];

	/// <summary>地形倍率（来自配置文件）。</summary>
	public static float TerrainMul(byte terrain) => _terrainMul[Math.Min((int)terrain, 5)];

	private static int Level(MapData d, int idx) => Math.Min((int)d.Elevation[idx], 6);

	private static float StepCost(MapData d, int a, int b, float dist)
	{
		int la = Level(d, a);
		int lb = Level(d, b);
		int dh = lb - la;
		float slope;
		if (dh > 0) slope = 1f + Config.UphillK * dh * dh;
		else if (dh < 0) slope = Math.Max(Config.DownhillMin, 1f - Config.DownhillK * (-dh));
		else slope = 1f;
		float altitude = 1f + Config.AltitudeK * lb;
		byte tb = d.Terrain[b];
		// 平地按目标格高度等级取各自代价；其他地形取地形倍率
		float terrain = tb == 0 ? _plainByHeight[lb] : TerrainMul(tb);
		return dist * terrain * slope * altitude;
	}

	private static float Octile(int dx, int dy)
	{
		dx = Math.Abs(dx);
		dy = Math.Abs(dy);
		return (dx + dy) + (_diag - 2f) * Math.Min(dx, dy);
	}

	/// <summary>
	/// 求起点到终点的代价最小路径。失败时返回 false，并给出原因（中文）。
	/// </summary>
	public static bool Find(MapData d, int sx, int sy, int gx, int gy,
		out List<(int x, int lat)> path, out float cost, out string error)
	{
		ReloadIfChanged();
		path = null;
		cost = 0f;
		error = null;
		int w = d.Width;
		int h = d.Height;

		if (sx < 0 || sx >= w || sy < 0 || sy >= h || gx < 0 || gx >= w || gy < 0 || gy >= h)
		{
			error = "坐标超出地图范围。";
			return false;
		}

		int s = sy * w + sx;
		int g = gy * w + gx;
		if (IsBlocked(d.Terrain[s]))
		{
			error = $"起点为{d.TerrainName(d.Terrain[s])}，无法通行。";
			return false;
		}
		if (IsBlocked(d.Terrain[g]))
		{
			error = $"终点为{d.TerrainName(d.Terrain[g])}，无法通行。";
			return false;
		}

		int n = w * h;
		var best = new float[n];
		var came = new int[n];
		var closed = new bool[n];
		for (int i = 0; i < n; i++)
		{
			best[i] = float.PositiveInfinity;
			came[i] = -1;
		}
		best[s] = 0f;

		var pq = new PriorityQueue<int, float>();
		pq.Enqueue(s, _minFactor * Octile(sx - gx, sy - gy));

		int[] ndx = { -1, 1, 0, 0, -1, 1, -1, 1 };
		int[] ndy = { 0, 0, -1, 1, -1, -1, 1, 1 };
		float[] ndist = { 1f, 1f, 1f, 1f, _diag, _diag, _diag, _diag };

		while (pq.TryDequeue(out int cur, out _))
		{
			if (closed[cur])
				continue;
			if (cur == g)
				break;
			closed[cur] = true;

			int cx = cur % w;
			int cy = cur / w;
			float gc = best[cur];
			for (int k = 0; k < 8; k++)
			{
				int nx = cx + ndx[k];
				int ny = cy + ndy[k];
				if (nx < 0 || nx >= w || ny < 0 || ny >= h)
					continue;
				int nb = ny * w + nx;
				if (closed[nb] || IsBlocked(d.Terrain[nb]))
					continue;

				// 水陆交界：进入或离开水域时，目标格高度不能高于出发格；并附加额外代价
				float extra = 0f;
				bool curWater = d.Terrain[cur] == WaterCode;
				bool nbWater = d.Terrain[nb] == WaterCode;
				if (curWater != nbWater)
				{
					if (Level(d, nb) > Level(d, cur))
						continue;
					extra = nbWater ? _enterWaterExtra : _leaveWaterExtra;
				}

				float ng = gc + StepCost(d, cur, nb, ndist[k]) + extra;
				if (ng < best[nb])
				{
					best[nb] = ng;
					came[nb] = cur;
					pq.Enqueue(nb, ng + _minFactor * Octile(nx - gx, ny - gy));
				}
			}
		}

		if (float.IsPositiveInfinity(best[g]))
		{
			error = "两点之间没有可通行的路线。";
			return false;
		}

		var result = new List<(int x, int lat)>();
		for (int cur = g; cur != -1; cur = came[cur])
			result.Add((cur % w, cur / w));
		result.Reverse();

		path = result;
		cost = best[g];
		return true;
	}

	/// <summary>路径的实际长度（公里），按格子中心的经纬度计算。</summary>
	public static double LengthKm(MapData d, List<(int x, int lat)> path)
	{
		double total = 0;
		for (int i = 1; i < path.Count; i++)
		{
			var a = path[i - 1];
			var b = path[i];
			double lat0 = d.LatOf((a.lat + b.lat) / 2);
			double dx = (d.LonOf(b.x) - d.LonOf(a.x)) * 111.32 * Math.Cos(lat0 * Math.PI / 180.0);
			double dy = (d.LatOf(b.lat) - d.LatOf(a.lat)) * 110.57;
			total += Math.Sqrt(dx * dx + dy * dy);
		}
		return total;
	}
}
