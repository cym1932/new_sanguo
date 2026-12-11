using System;
using System.Collections.Generic;
using Godot;

namespace MapEditor3D;

/// <summary>
/// 行政区划边界（参考 2D 版规则）：相邻两格的郡编号都非 0 且不同则画边界；
/// 所属州不同画金色（州界），州相同只是郡不同画青色（郡界）。
/// 边界以带宽度的色带形式贴合在地表上，随地形高度起伏。
/// </summary>
public partial class Map3DRoot
{
	private static readonly Color ProvinceBorderColor = new Color(1f, 0.8f, 0.2f);
	private static readonly Color CommanderyBorderColor = new Color(0.35f, 0.95f, 1f);
	/// <summary>色带半宽（世界单位，即格）。</summary>
	private const float BorderHalfWidth = 0.07f;
	/// <summary>色带相对地表抬高的量，避免与地形穿插。</summary>
	private const float BorderLift = 0.06f;

	private MeshInstance3D _provBorderMi;
	private MeshInstance3D _cmdBorderMi;
	private StandardMaterial3D _borderMat;

	private void BuildBorderNodes()
	{
		_borderMat = new StandardMaterial3D
		{
			VertexColorUseAsAlbedo = true,
			ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
			CullMode = BaseMaterial3D.CullModeEnum.Disabled,
		};
		_cmdBorderMi = new MeshInstance3D
		{
			Name = "CommanderyBorders",
			MaterialOverride = _borderMat,
			CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
		};
		_provBorderMi = new MeshInstance3D
		{
			Name = "ProvinceBorders",
			MaterialOverride = _borderMat,
			CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
		};
		AddChild(_cmdBorderMi);
		AddChild(_provBorderMi);
	}

	/// <summary>依据当前地表高度重建边界色带（地形改动后也需要重建）。</summary>
	private void RebuildBorders()
	{
		if (_data == null || _cmdBorderMi == null)
			return;

		int w = _data.Width;
		int h = _data.Height;
		ushort[] grid = _data.CommanderyGrid;
		string[] provinceOf = BuildProvinceLookup();

		var provV = new List<Vector3>();
		var provC = new List<Color>();
		var cmdV = new List<Vector3>();
		var cmdC = new List<Color>();

		if (grid.Length == w * h)
		{
			for (int lat = 0; lat < h; lat++)
			{
				int row = h - 1 - lat;
				for (int x = 0; x < w; x++)
				{
					int idx = lat * w + x;
					ushort id = grid[idx];
					if (id == 0)
						continue;

					// 东侧边界（与 x+1 格）
					if (x + 1 < w)
					{
						ushort idb = grid[idx + 1];
						if (idb != 0 && idb != id)
						{
							bool prov = ProvinceDiffers(provinceOf, id, idb);
							float xw = x + 1 - w * 0.5f;
							float z0 = row - h * 0.5f;
							if (prov)
								AddRibbonAlongZ(provV, provC, xw, z0, z0 + 1f, ProvinceBorderColor);
							else
								AddRibbonAlongZ(cmdV, cmdC, xw, z0, z0 + 1f, CommanderyBorderColor);
						}
					}

					// 北侧边界（与 lat+1 格，即 row-1）
					if (lat + 1 < h)
					{
						ushort idb = grid[idx + w];
						if (idb != 0 && idb != id)
						{
							bool prov = ProvinceDiffers(provinceOf, id, idb);
							float zw = row - h * 0.5f;
							float x0 = x - w * 0.5f;
							if (prov)
								AddRibbonAlongX(provV, provC, zw, x0, x0 + 1f, ProvinceBorderColor);
							else
								AddRibbonAlongX(cmdV, cmdC, zw, x0, x0 + 1f, CommanderyBorderColor);
						}
					}
				}
			}
		}

		_provBorderMi.Mesh = MakeColoredMesh(provV, provC);
		_cmdBorderMi.Mesh = MakeColoredMesh(cmdV, cmdC);
	}

	/// <summary>郡编号 -> 所属州名称（编号越界或无效时为 null）。</summary>
	private string[] BuildProvinceLookup()
	{
		int maxId = 0;
		foreach (CommanderyInfo cmd in _data.Commanderies)
			maxId = Math.Max(maxId, cmd.Id);

		var provinceOf = new string[maxId + 1];
		foreach (CommanderyInfo cmd in _data.Commanderies)
			provinceOf[cmd.Id] = cmd.Province;
		return provinceOf;
	}

	private static bool ProvinceDiffers(string[] provinceOf, ushort a, ushort b)
	{
		string pa = a < provinceOf.Length ? provinceOf[a] : null;
		string pb = b < provinceOf.Length ? provinceOf[b] : null;
		return pa != pb;
	}

	/// <summary>沿 z 方向（固定 x = xw）的一条边界，分段贴合地表。</summary>
	private void AddRibbonAlongZ(List<Vector3> verts, List<Color> cols, float xw, float z0, float z1, Color color)
	{
		const int segs = 2;
		for (int s = 0; s < segs; s++)
		{
			float za = z0 + (z1 - z0) * s / segs;
			float zb = z0 + (z1 - z0) * (s + 1) / segs;
			float ya = SurfaceAt(xw, za);
			float yb = SurfaceAt(xw, zb);
			if (float.IsNaN(ya) || float.IsNaN(yb))
				continue;
			ya += BorderLift;
			yb += BorderLift;
			Vector3 a = new Vector3(xw - BorderHalfWidth, ya, za);
			Vector3 b = new Vector3(xw + BorderHalfWidth, ya, za);
			Vector3 c = new Vector3(xw + BorderHalfWidth, yb, zb);
			Vector3 d = new Vector3(xw - BorderHalfWidth, yb, zb);
			verts.Add(a); verts.Add(b); verts.Add(c);
			verts.Add(a); verts.Add(c); verts.Add(d);
			for (int k = 0; k < 6; k++)
				cols.Add(color);
		}
	}

	/// <summary>沿 x 方向（固定 z = zw）的一条边界，分段贴合地表。</summary>
	private void AddRibbonAlongX(List<Vector3> verts, List<Color> cols, float zw, float x0, float x1, Color color)
	{
		const int segs = 2;
		for (int s = 0; s < segs; s++)
		{
			float xa = x0 + (x1 - x0) * s / segs;
			float xb = x0 + (x1 - x0) * (s + 1) / segs;
			float ya = SurfaceAt(xa, zw);
			float yb = SurfaceAt(xb, zw);
			if (float.IsNaN(ya) || float.IsNaN(yb))
				continue;
			ya += BorderLift;
			yb += BorderLift;
			Vector3 a = new Vector3(xa, ya, zw - BorderHalfWidth);
			Vector3 b = new Vector3(xa, ya, zw + BorderHalfWidth);
			Vector3 c = new Vector3(xb, yb, zw + BorderHalfWidth);
			Vector3 d = new Vector3(xb, yb, zw - BorderHalfWidth);
			verts.Add(a); verts.Add(b); verts.Add(c);
			verts.Add(a); verts.Add(c); verts.Add(d);
			for (int k = 0; k < 6; k++)
				cols.Add(color);
		}
	}

	private static ArrayMesh MakeColoredMesh(List<Vector3> verts, List<Color> cols)
	{
		if (verts.Count == 0)
			return null;

		var arrays = new Godot.Collections.Array();
		arrays.Resize((int)Mesh.ArrayType.Max);
		arrays[(int)Mesh.ArrayType.Vertex] = verts.ToArray();
		arrays[(int)Mesh.ArrayType.Color] = cols.ToArray();

		var mesh = new ArrayMesh();
		mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
		return mesh;
	}
}
