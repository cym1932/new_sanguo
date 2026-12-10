using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using Godot;
using FileAccess = System.IO.FileAccess;

namespace MapEditor3D;

/// <summary>城池信息，与 map_cities.bin 对应。</summary>
public sealed class CityInfo
{
	public string Name = "";
	public string Province = "";
	public string Commandery = "";
	public bool IsCapital;
	public byte Level;
	public ushort LonIdx;
	public ushort LatIdx;
	public uint Pop262;
	public uint Pop184;
	public byte SizeW = 1;
	public byte SizeH = 1;
	public ushort CommanderyId;

	/// <summary>城池左上角格子（格子坐标 X）。</summary>
	public int TopLeftX => LonIdx - SizeW / 2;

	/// <summary>城池左上角格子（纬度索引 Y）。</summary>
	public int TopLeftY => LatIdx - SizeH / 2;

	/// <summary>判断某格子是否属于该城池（宽度 SizeW、高度 SizeH）。</summary>
	public bool Contains(int x, int lat)
	{
		int x0 = TopLeftX;
		int y0 = TopLeftY;
		return x >= x0 && x < x0 + SizeW && lat >= y0 && lat < y0 + SizeH;
	}
}

/// <summary>郡（含所属州与郡治所位置），对应 map_commanderies.bin。</summary>
public sealed class CommanderyInfo
{
	public ushort Id;
	public string Name = "";
	public string Province = "";
	public int SeatX;
	public int SeatY;
	public string SeatCity = "";
}

/// <summary>
/// 地图数据：地形 / 高度 / 地名 / 城池 / 郡。
/// 二进制格式与 generate_map_v7.py 等脚本生成的文件一致。
/// 格子数组按纬度索引存储：index = lat * Width + x，lat = 0 对应最南端（北纬 20 度）。
/// </summary>
public sealed class MapData
{
	public const int DefaultWidth = 500;
	public const int DefaultHeight = 400;

	public int Width = DefaultWidth;
	public int Height = DefaultHeight;

	public float LonMin = 98f;
	public float LonMax = 123f;
	public float LatMin = 20f;
	public float LatMax = 40f;
	public float CellSize = 0.05f;

	public byte[] Terrain = Array.Empty<byte>();
	public byte[] Elevation = Array.Empty<byte>();
	public string[] Names = Array.Empty<string>();
	public List<CityInfo> Cities = new();
	public List<CommanderyInfo> Commanderies = new();
	public ushort[] CommanderyGrid = Array.Empty<ushort>();
	private readonly Dictionary<ushort, CommanderyInfo> _commanderyById = new();

	public static readonly string[] TerrainNames =
	{
		"平地", "山地", "水域", "海洋", "高原", "不可通行"
	};

	private static readonly Color[] TerrainBaseColors =
	{
		new Color(0.24f, 0.64f, 0.24f), // 平地：绿色
		new Color(0.58f, 0.38f, 0.18f), // 山地：棕褐色
		new Color(0.12f, 0.36f, 0.85f), // 水域：蓝色
		new Color(0.16f, 0.50f, 0.98f), // 海洋：深蓝色
		new Color(0.86f, 0.81f, 0.68f), // 高原：浅米色
		new Color(0.42f, 0.40f, 0.46f), // 不可通行：暗灰色
	};

	public int Index(int x, int lat) => lat * Width + x;

	/// <summary>纬度索引 -> 屏幕行号（北在上，南在下）。</summary>
	public int DisplayRow(int lat) => Height - 1 - lat;

	public string TerrainName(byte terrain) =>
		terrain < TerrainNames.Length ? TerrainNames[terrain] : "未知";

	public float LonOf(int x) => LonMin + CellSize * (x + 0.5f);
	public float LatOf(int lat) => LatMin + CellSize * (lat + 0.5f);

	/// <summary>地形基色 + 高度亮度：高度越高越亮。</summary>
	public static Color ColorFor(byte terrain, byte height)
	{
		terrain = (byte)Math.Clamp((int)terrain, 0, TerrainBaseColors.Length - 1);
		float k = height >= 10
			? 1.0f
			: 0.45f + 0.08f * Math.Clamp((int)height, 0, 6); // 0.45 ~ 0.93
		Color b = TerrainBaseColors[terrain];
		return new Color(b.R * k, b.G * k, b.B * k, 1f);
	}

	// ------------------------------------------------------------
	// 载入
	// ------------------------------------------------------------

	public static MapData Load(string dir)
	{
		if (string.IsNullOrWhiteSpace(dir))
			throw new InvalidDataException("数据目录为空。");

		var data = new MapData();
		data.LoadMetadata(dir);
		data.LoadTerrain(dir);
		data.LoadElevation(dir);
		data.LoadNames(dir);
		data.LoadCities(dir);
		data.LoadCommanderies(dir);
		data.SyncCityCommanderies();
		return data;
	}

	private void LoadMetadata(string dir)
	{
		string path = Path.Combine(dir, "map_metadata.json");
		if (!File.Exists(path))
			return;

		try
		{
			using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path, Encoding.UTF8));
			JsonElement root = doc.RootElement;
			if (root.TryGetProperty("lon_min", out JsonElement e)) LonMin = e.GetSingle();
			if (root.TryGetProperty("lon_max", out e)) LonMax = e.GetSingle();
			if (root.TryGetProperty("lat_min", out e)) LatMin = e.GetSingle();
			if (root.TryGetProperty("lat_max", out e)) LatMax = e.GetSingle();
			if (root.TryGetProperty("cell_size", out e)) CellSize = e.GetSingle();
		}
		catch (Exception ex)
		{
			GD.PushWarning("读取 map_metadata.json 失败，使用默认范围：" + ex.Message);
		}
	}

	private void LoadTerrain(string dir)
	{
		byte[] bytes = File.ReadAllBytes(Path.Combine(dir, "map_terrain.bin"));
		if (bytes.Length < 8 || bytes[0] != (byte)'T' || bytes[1] != (byte)'R' || bytes[2] != (byte)'N')
			throw new InvalidDataException("map_terrain.bin 文件头无效。");

		int w = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(4, 2));
		int h = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(6, 2));
		int count = w * h;
		if (bytes.Length - 8 < count)
			throw new InvalidDataException("map_terrain.bin 数据长度不足。");

		Width = w;
		Height = h;
		Terrain = new byte[count];
		Buffer.BlockCopy(bytes, 8, Terrain, 0, count);
	}

	private void LoadElevation(string dir)
	{
		byte[] bytes = File.ReadAllBytes(Path.Combine(dir, "map_height.bin"));
		if (bytes.Length < 8 || bytes[0] != (byte)'H' || bytes[1] != (byte)'G' || bytes[2] != (byte)'T')
			throw new InvalidDataException("map_height.bin 文件头无效。");

		int w = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(4, 2));
		int h = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(6, 2));
		if (w != Width || h != Height)
			throw new InvalidDataException("map_height.bin 尺寸与地形文件不一致。");

		int count = Width * Height;
		if (bytes.Length - 8 < count)
			throw new InvalidDataException("map_height.bin 数据长度不足。");

		Elevation = new byte[count];
		Buffer.BlockCopy(bytes, 8, Elevation, 0, count);
	}

	private void LoadNames(string dir)
	{
		string path = Path.Combine(dir, "map_location_names.bin");
		Names = new string[Width * Height];
		for (int i = 0; i < Names.Length; i++)
			Names[i] = "";

		if (!File.Exists(path))
			return;

		byte[] bytes = File.ReadAllBytes(path);
		if (bytes.Length < 8 || bytes[0] != (byte)'L' || bytes[1] != (byte)'O' || bytes[2] != (byte)'C')
			throw new InvalidDataException("map_location_names.bin 文件头无效。");

		int w = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(4, 2));
		int h = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(6, 2));
		if (w != Width || h != Height)
			throw new InvalidDataException("map_location_names.bin 尺寸与地图不一致。");

		int offset = 8;
		int total = Width * Height;
		for (int i = 0; i < total; i++)
		{
			if (offset >= bytes.Length)
				break;
			int len = bytes[offset++];
			if (len == 0)
				continue;
			if (offset + len > bytes.Length)
				break;
			Names[i] = Encoding.UTF8.GetString(bytes, offset, len);
			offset += len;
		}
	}

	private void LoadCities(string dir)
	{
		Cities = new List<CityInfo>();
		string path = Path.Combine(dir, "map_cities.bin");
		if (!File.Exists(path))
			return;

		byte[] bytes = File.ReadAllBytes(path);
		if (bytes.Length < 9 || bytes[0] != (byte)'C' || bytes[1] != (byte)'T' || bytes[2] != (byte)'Y')
			throw new InvalidDataException("map_cities.bin 文件头无效。");

		byte version = bytes[3];
		uint count = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4, 4));
		int offset = 8;
		for (int i = 0; i < count; i++)
		{
			var c = new CityInfo();
			c.Name = ReadString(bytes, ref offset);
			c.Province = ReadString(bytes, ref offset);
			c.Commandery = ReadString(bytes, ref offset);

			int fixedSize = version >= 3 ? 18 : version >= 2 ? 16 : 14;
			if (offset + fixedSize > bytes.Length)
				break;

			c.IsCapital = bytes[offset++] != 0;
			c.Level = bytes[offset++];
			c.LonIdx = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(offset, 2));
			offset += 2;
			c.LatIdx = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(offset, 2));
			offset += 2;
			c.Pop262 = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset, 4));
			offset += 4;
			c.Pop184 = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset, 4));
			offset += 4;

			if (version >= 2)
			{
				c.SizeW = bytes[offset++];
				c.SizeH = bytes[offset++];
				if (c.SizeW == 0) c.SizeW = 1;
				if (c.SizeH == 0) c.SizeH = 1;
			}
			else
			{
				c.SizeW = Math.Max((byte)1, c.Level);
				c.SizeH = Math.Max((byte)1, c.Level);
			}

			if (version >= 3)
			{
				c.CommanderyId = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(offset, 2));
				offset += 2;
			}

			Cities.Add(c);
		}
	}

	private static string ReadString(byte[] bytes, ref int offset)
	{
		if (offset >= bytes.Length)
			return "";
		int len = bytes[offset++];
		if (offset + len > bytes.Length)
		{
			offset = bytes.Length;
			return "";
		}
		string s = Encoding.UTF8.GetString(bytes, offset, len);
		offset += len;
		return s;
	}

	private void LoadCommanderies(string dir)
	{
		Commanderies = new List<CommanderyInfo>();
		_commanderyById.Clear();
		CommanderyGrid = new ushort[Width * Height];

		string path = Path.Combine(dir, "map_commanderies.bin");
		if (!File.Exists(path))
			return;

		byte[] bytes = File.ReadAllBytes(path);
		if (bytes.Length < 10 || bytes[0] != (byte)'C' || bytes[1] != (byte)'M' || bytes[2] != (byte)'D')
			throw new InvalidDataException("map_commanderies.bin 文件头无效。");

		int w = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(4, 2));
		int h = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(6, 2));
		int count = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(8, 2));
		int offset = 10;

		for (int i = 0; i < count; i++)
		{
			if (offset + 2 > bytes.Length)
				break;
			var cmd = new CommanderyInfo
			{
				Id = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(offset, 2)),
			};
			offset += 2;
			cmd.Name = ReadString(bytes, ref offset);
			cmd.Province = ReadString(bytes, ref offset);
			if (offset + 4 > bytes.Length)
				break;
			cmd.SeatX = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(offset, 2));
			offset += 2;
			cmd.SeatY = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(offset, 2));
			offset += 2;
			cmd.SeatCity = ReadString(bytes, ref offset);
			Commanderies.Add(cmd);
			_commanderyById[cmd.Id] = cmd;
		}

		if (w == Width && h == Height && bytes.Length - offset >= w * h * 2)
		{
			for (int i = 0; i < w * h; i++)
				CommanderyGrid[i] = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(offset + i * 2, 2));
		}
		else
		{
			GD.PushWarning("map_commanderies.bin 尺寸与地图不一致，忽略分界网格。");
		}
	}

	private void SyncCityCommanderies()
	{
		if (Commanderies.Count == 0)
			return;

		foreach (CityInfo city in Cities)
		{
			if (city.CommanderyId != 0 && _commanderyById.TryGetValue(city.CommanderyId, out CommanderyInfo cmd))
			{
				city.Province = cmd.Province;
				city.Commandery = cmd.Name;
			}
			else
			{
				AssignNearestCommandery(city);
			}
		}
	}

	/// <summary>按直线距离（经度按纬度余弦缩放）找最近的郡治所并写入郡编号。</summary>
	public void AssignNearestCommandery(CityInfo city)
	{
		if (city == null || Commanderies.Count == 0)
			return;

		double latRad = (LatMin + CellSize * (city.LatIdx + 0.5)) * Math.PI / 180.0;
		double cosLat = Math.Cos(latRad);
		CommanderyInfo best = null;
		double bestD = double.MaxValue;

		foreach (CommanderyInfo cmd in Commanderies)
		{
			double dx = (city.LonIdx - cmd.SeatX) * CellSize * cosLat;
			double dy = (city.LatIdx - cmd.SeatY) * CellSize;
			double d = dx * dx + dy * dy;
			if (d < bestD - 1e-12 || (Math.Abs(d - bestD) <= 1e-12 && (best == null || cmd.Id < best.Id)))
			{
				bestD = d;
				best = cmd;
			}
		}

		if (best != null)
		{
			city.CommanderyId = best.Id;
			city.Province = best.Province;
			city.Commandery = best.Name;
		}
	}

	public CommanderyInfo GetCommandery(ushort id)
	{
		return id != 0 && _commanderyById.TryGetValue(id, out CommanderyInfo cmd) ? cmd : null;
	}

	// ------------------------------------------------------------
	// 保存
	// ------------------------------------------------------------

	public void Save(string dir)
	{
		Directory.CreateDirectory(dir);
		SaveTerrain(dir);
		SaveElevation(dir);
		SaveNames(dir);
		SaveCities(dir);
		SaveCommanderies(dir);
	}

	private void SaveCommanderies(string dir)
	{
		if (Commanderies.Count == 0 || CommanderyGrid.Length != Width * Height)
			return;

		using FileStream fs = new FileStream(Path.Combine(dir, "map_commanderies.bin"), FileMode.Create, FileAccess.Write);
		using var bw = new BinaryWriter(fs);
		bw.Write(new[] { (byte)'C', (byte)'M', (byte)'D', (byte)1 });
		bw.Write((ushort)Width);
		bw.Write((ushort)Height);
		bw.Write((ushort)Commanderies.Count);

		foreach (CommanderyInfo cmd in Commanderies)
		{
			bw.Write(cmd.Id);
			WriteString(bw, cmd.Name);
			WriteString(bw, cmd.Province);
			bw.Write((short)cmd.SeatX);
			bw.Write((short)cmd.SeatY);
			WriteString(bw, cmd.SeatCity);
		}

		foreach (ushort id in CommanderyGrid)
			bw.Write(id);
	}

	private void SaveTerrain(string dir)
	{
		using FileStream fs = new FileStream(Path.Combine(dir, "map_terrain.bin"), FileMode.Create, FileAccess.Write);
		using var bw = new BinaryWriter(fs);
		bw.Write(new[] { (byte)'T', (byte)'R', (byte)'N', (byte)1 });
		bw.Write((ushort)Width);
		bw.Write((ushort)Height);
		bw.Write(Terrain);
	}

	private void SaveElevation(string dir)
	{
		using FileStream fs = new FileStream(Path.Combine(dir, "map_height.bin"), FileMode.Create, FileAccess.Write);
		using var bw = new BinaryWriter(fs);
		bw.Write(new[] { (byte)'H', (byte)'G', (byte)'T', (byte)1 });
		bw.Write((ushort)Width);
		bw.Write((ushort)Height);
		bw.Write(Elevation);
	}

	private void SaveNames(string dir)
	{
		using FileStream fs = new FileStream(Path.Combine(dir, "map_location_names.bin"), FileMode.Create, FileAccess.Write);
		using var bw = new BinaryWriter(fs);
		bw.Write(new[] { (byte)'L', (byte)'O', (byte)'C', (byte)1 });
		bw.Write((ushort)Width);
		bw.Write((ushort)Height);

		int total = Width * Height;
		for (int i = 0; i < total; i++)
		{
			byte[] nameBytes = Encoding.UTF8.GetBytes(Names[i] ?? "");
			int len = Math.Min(nameBytes.Length, 255);
			bw.Write((byte)len);
			if (len > 0)
				bw.Write(nameBytes, 0, len);
		}
	}

	private void SaveCities(string dir)
	{
		using FileStream fs = new FileStream(Path.Combine(dir, "map_cities.bin"), FileMode.Create, FileAccess.Write);
		using var bw = new BinaryWriter(fs);
		bw.Write(new[] { (byte)'C', (byte)'T', (byte)'Y', (byte)3 });
		bw.Write((uint)Cities.Count);
		foreach (CityInfo c in Cities)
		{
			WriteString(bw, c.Name);
			WriteString(bw, c.Province);
			WriteString(bw, c.Commandery);
			bw.Write((byte)(c.IsCapital ? 1 : 0));
			bw.Write(c.Level);
			bw.Write(c.LonIdx);
			bw.Write(c.LatIdx);
			bw.Write(c.Pop262);
			bw.Write(c.Pop184);
			bw.Write(c.SizeW == 0 ? (byte)1 : c.SizeW);
			bw.Write(c.SizeH == 0 ? (byte)1 : c.SizeH);
			bw.Write(c.CommanderyId);
		}
	}

	private static void WriteString(BinaryWriter bw, string s)
	{
		byte[] bytes = Encoding.UTF8.GetBytes(s ?? "");
		int len = Math.Min(bytes.Length, 255);
		bw.Write((byte)len);
		if (len > 0)
			bw.Write(bytes, 0, len);
	}
}
