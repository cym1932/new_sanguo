using System;
using System.Collections.Generic;
using Godot;

namespace MapEditor3D;

/// <summary>3D 模型构建：地形网格、碰撞高度场、地形装饰、城池建模。</summary>
public partial class Map3DRoot
{
	/// <summary>高度等级 0~6 对应的地面高度（世界单位，1 单位 = 1 格）。</summary>
	private static readonly float[] LevelHeights = { 0.15f, 0.9f, 1.7f, 2.7f, 4.0f, 6.0f, 9.0f };
	private const float PlateauHeight = 5.5f;
	private const float WaterHeight = -0.5f;
	private const float OceanHeight = -1.2f;

	private sealed class CityView
	{
		public CityInfo City;
		public Node3D Node;
		public Label3D Label;
	}

	private MeshInstance3D _terrainMi;
	private MeshInstance3D _waterMi;
	private PlaneMesh _waterMesh;
	private HeightMapShape3D _heightShape;
	private MultiMeshInstance3D _treeMmi;
	private MultiMeshInstance3D _peakMmi;
	private MultiMeshInstance3D _rockMmi;
	private CylinderMesh _treeMesh;
	private CylinderMesh _peakMesh;
	private SphereMesh _rockMesh;
	private Node3D _citiesRoot;
	private MeshInstance3D _ring;
	private CylinderMesh _ringMesh;
	private float _ringRadiusShown = -1f;
	private MeshInstance3D _selBox;
	private BoxMesh _selBoxMesh;
	private float[] _cornerY = Array.Empty<float>();
	private readonly List<CityView> _cityViews = new();

	private StandardMaterial3D _terrainMat;
	private StandardMaterial3D _waterMat;
	private StandardMaterial3D _treeMat;
	private StandardMaterial3D _peakMat;
	private StandardMaterial3D _rockMat;
	private StandardMaterial3D _wallMat;
	private StandardMaterial3D _roofMat;
	private StandardMaterial3D _capitalRoofMat;
	private StandardMaterial3D _platformMat;
	private StandardMaterial3D _ringMat;
	private StandardMaterial3D _selMat;

	private void BuildWorldNodes()
	{
		_terrainMat = new StandardMaterial3D
		{
			VertexColorUseAsAlbedo = true,
			Roughness = 0.95f,
			CullMode = BaseMaterial3D.CullModeEnum.Disabled,
		};
		_waterMat = new StandardMaterial3D
		{
			Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
			AlbedoColor = new Color(0.2f, 0.5f, 0.85f, 0.45f),
			Roughness = 0.15f,
			Metallic = 0.2f,
			CullMode = BaseMaterial3D.CullModeEnum.Disabled,
		};
		_treeMat = new StandardMaterial3D { AlbedoColor = new Color(0.14f, 0.38f, 0.14f), Roughness = 0.9f };
		_peakMat = new StandardMaterial3D { AlbedoColor = new Color(0.52f, 0.47f, 0.42f), Roughness = 0.95f };
		_rockMat = new StandardMaterial3D { AlbedoColor = new Color(0.32f, 0.32f, 0.36f), Roughness = 0.9f };
		_wallMat = new StandardMaterial3D { AlbedoColor = new Color(0.86f, 0.82f, 0.72f), Roughness = 0.8f };
		_roofMat = new StandardMaterial3D { AlbedoColor = new Color(0.55f, 0.18f, 0.14f), Roughness = 0.7f };
		_capitalRoofMat = new StandardMaterial3D
		{
			AlbedoColor = new Color(0.95f, 0.75f, 0.2f),
			Metallic = 0.6f,
			Roughness = 0.4f,
		};
		_platformMat = new StandardMaterial3D { AlbedoColor = new Color(0.45f, 0.45f, 0.47f), Roughness = 0.9f };
		_ringMat = new StandardMaterial3D
		{
			AlbedoColor = new Color(0.3f, 0.9f, 1f, 0.5f),
			Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
			ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
		};
		_selMat = new StandardMaterial3D
		{
			AlbedoColor = new Color(1f, 0.85f, 0.2f, 0.35f),
			Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
			ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
		};

		// 地面碰撞体（高度场与地形网格顶点一一对应）
		var ground = new StaticBody3D { Name = "Ground" };
		_heightShape = new HeightMapShape3D();
		ground.AddChild(new CollisionShape3D { Name = "Shape", Shape = _heightShape });
		AddChild(ground);

		_terrainMi = new MeshInstance3D { Name = "Terrain", MaterialOverride = _terrainMat };
		AddChild(_terrainMi);

		_waterMesh = new PlaneMesh();
		_waterMi = new MeshInstance3D
		{
			Name = "Water",
			Mesh = _waterMesh,
			MaterialOverride = _waterMat,
			CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
		};
		AddChild(_waterMi);

		_treeMesh = new CylinderMesh { TopRadius = 0f, BottomRadius = 0.45f, Height = 2.2f, RadialSegments = 6 };
		_treeMesh.Material = _treeMat;
		_peakMesh = new CylinderMesh { TopRadius = 0.15f, BottomRadius = 1.4f, Height = 3.0f, RadialSegments = 6 };
		_peakMesh.Material = _peakMat;
		_rockMesh = new SphereMesh { Radius = 0.5f, Height = 0.8f, RadialSegments = 6, Rings = 3 };
		_rockMesh.Material = _rockMat;

		_treeMmi = new MultiMeshInstance3D { Name = "Trees" };
		_peakMmi = new MultiMeshInstance3D { Name = "Peaks" };
		_rockMmi = new MultiMeshInstance3D { Name = "Rocks" };
		AddChild(_treeMmi);
		AddChild(_peakMmi);
		AddChild(_rockMmi);

		_citiesRoot = new Node3D { Name = "Cities" };
		AddChild(_citiesRoot);

		_ringMesh = new CylinderMesh
		{
			TopRadius = 0.5f,
			BottomRadius = 0.5f,
			Height = 0.08f,
			RadialSegments = 32,
		};
		_ringMesh.Material = _ringMat;
		_ring = new MeshInstance3D { Name = "Cursor", Mesh = _ringMesh, Visible = false, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
		AddChild(_ring);

		_selBoxMesh = new BoxMesh { Size = new Vector3(1f, 0.12f, 1f) };
		_selBoxMesh.Material = _selMat;
		_selBox = new MeshInstance3D { Name = "Selection", Mesh = _selBoxMesh, Visible = false, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
		AddChild(_selBox);
	}

	// ------------------------------------------------------------
	// 高度与颜色
	// ------------------------------------------------------------

	private static float CellHeight(byte terrain, byte elevation)
	{
		if (terrain == 2) return WaterHeight;
		if (terrain == 3) return OceanHeight;
		if (terrain == 4 || elevation == 10) return PlateauHeight;
		return LevelHeights[Math.Clamp((int)elevation, 0, 6)];
	}

	private static Color CellColor(byte terrain, byte elevation, int cx, int row)
	{
		float jit = (Hash01(cx, row, 7) - 0.5f) * 0.06f;
		int lv = Math.Clamp((int)elevation, 0, 6);
		float k = lv / 6f;
		Color c;
		switch (terrain)
		{
			case 0: c = new Color(0.34f + 0.10f * k, 0.55f - 0.02f * k, 0.24f + 0.03f * k); break;
			case 1: c = new Color(0.46f + 0.03f * k, 0.40f, 0.33f); break;
			case 2: c = new Color(0.18f, 0.42f, 0.72f); break;
			case 3: c = new Color(0.07f, 0.24f, 0.52f); break;
			case 4: c = new Color(0.80f, 0.70f, 0.48f); break;
			default: c = new Color(0.30f, 0.30f, 0.33f); break;
		}
		return new Color(c.R + jit, c.G + jit, c.B + jit);
	}

	/// <summary>确定性伪随机数 [0,1)，用于装饰物的摆放与朝向。</summary>
	private static float Hash01(int x, int y, uint salt)
	{
		unchecked
		{
			uint h = (uint)x * 374761393u + (uint)y * 668265263u + salt * 2246822519u;
			h = (h ^ (h >> 13)) * 1274126177u;
			h ^= h >> 16;
			return (h & 0xFFFFFFu) / 16777216f;
		}
	}

	private float CellCenterY(int cx, int row)
	{
		int cw = _data.Width + 1;
		int i = row * cw + cx;
		return (_cornerY[i] + _cornerY[i + 1] + _cornerY[i + cw] + _cornerY[i + cw + 1]) * 0.25f;
	}

	/// <summary>
	/// 足迹中心的世界坐标（格子坐标系 (x0, y0) 为最南西角的纬度索引，sw/sh 为宽高）。
	/// </summary>
	private Vector3 FootprintWorldCenter(int x0, int y0, int sw, int sh)
	{
		int w = _data.Width;
		int h = _data.Height;
		float cxC = x0 + sw * 0.5f;
		float czC = h - y0 - sh * 0.5f;
		int gx = Math.Clamp((int)MathF.Round(cxC), 0, w);
		int gr = Math.Clamp((int)MathF.Round(czC), 0, h);
		float y = _cornerY[gr * (w + 1) + gx];
		return new Vector3(cxC - w * 0.5f, y, czC - h * 0.5f);
	}

	// ------------------------------------------------------------
	// 地形网格 + 碰撞高度场
	// ------------------------------------------------------------

	private void RebuildTerrain()
	{
		if (_data == null)
			return;

		int w = _data.Width;
		int h = _data.Height;
		int cw = w + 1;
		int ch = h + 1;

		// 单元格数据（按显示行 row 排列：row = h - 1 - lat）
		var cellY = new float[w * h];
		var cellCol = new Color[w * h];
		for (int row = 0; row < h; row++)
		{
			for (int cx = 0; cx < w; cx++)
			{
				int src = (h - 1 - row) * w + cx;
				byte t = _data.Terrain[src];
				byte e = _data.Elevation[src];
				int ri = row * w + cx;
				cellY[ri] = CellHeight(t, e);
				cellCol[ri] = CellColor(t, e, cx, row);
			}
		}

		// 角点：取周围最多 4 个格子的平均，使地形之间平滑过渡
		var verts = new Vector3[cw * ch];
		var cols = new Color[cw * ch];
		_cornerY = new float[cw * ch];
		for (int row = 0; row <= h; row++)
		{
			for (int gx = 0; gx <= w; gx++)
			{
				float sy = 0f;
				float r = 0f, g = 0f, b = 0f;
				int n = 0;
				for (int dr = -1; dr <= 0; dr++)
				{
					for (int dx = -1; dx <= 0; dx++)
					{
						int rr = row + dr;
						int cc = gx + dx;
						if (rr < 0 || rr >= h || cc < 0 || cc >= w)
							continue;
						int ri = rr * w + cc;
						sy += cellY[ri];
						Color c = cellCol[ri];
						r += c.R;
						g += c.G;
						b += c.B;
						n++;
					}
				}

				int vi = row * cw + gx;
				float y = n > 0 ? sy / n : 0f;
				_cornerY[vi] = y;
				verts[vi] = new Vector3(gx - w * 0.5f, y, row - h * 0.5f);
				cols[vi] = n > 0 ? new Color(r / n, g / n, b / n) : new Color(0f, 0f, 0f);
			}
		}

		var norms = new Vector3[cw * ch];
		for (int row = 0; row <= h; row++)
		{
			for (int gx = 0; gx <= w; gx++)
			{
				int gl = Math.Max(gx - 1, 0);
				int gr = Math.Min(gx + 1, w);
				int rd = Math.Max(row - 1, 0);
				int ru = Math.Min(row + 1, h);
				float dydx = (_cornerY[row * cw + gr] - _cornerY[row * cw + gl]) / (gr - gl);
				float dydz = (_cornerY[ru * cw + gx] - _cornerY[rd * cw + gx]) / (ru - rd);
				norms[row * cw + gx] = new Vector3(-dydx, 1f, -dydz).Normalized();
			}
		}

		var idx = new int[w * h * 6];
		int k = 0;
		for (int row = 0; row < h; row++)
		{
			for (int cx = 0; cx < w; cx++)
			{
				int a = row * cw + cx;
				int b = a + 1;
				int c = a + cw;
				int d = c + 1;
				idx[k++] = a;
				idx[k++] = c;
				idx[k++] = b;
				idx[k++] = b;
				idx[k++] = c;
				idx[k++] = d;
			}
		}

		var arrays = new Godot.Collections.Array();
		arrays.Resize((int)Mesh.ArrayType.Max);
		arrays[(int)Mesh.ArrayType.Vertex] = verts;
		arrays[(int)Mesh.ArrayType.Normal] = norms;
		arrays[(int)Mesh.ArrayType.Color] = cols;
		arrays[(int)Mesh.ArrayType.Index] = idx;

		var mesh = new ArrayMesh();
		mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
		_terrainMi.Mesh = mesh;

		_heightShape.MapWidth = cw;
		_heightShape.MapDepth = ch;
		_heightShape.MapData = _cornerY;

		_waterMesh.Size = new Vector2(w + 30f, h + 30f);

		RebuildProps();
	}

	// ------------------------------------------------------------
	// 地形装饰：树木（平原）、山峰（山地）、岩石（不可通行 / 高原边缘）
	// ------------------------------------------------------------

	private void RebuildProps()
	{
		if (_data == null)
			return;

		int w = _data.Width;
		int h = _data.Height;
		var trees = new List<Transform3D>();
		var peaks = new List<Transform3D>();
		var rocks = new List<Transform3D>();

		for (int row = 0; row < h; row++)
		{
			for (int cx = 0; cx < w; cx++)
			{
				int src = (h - 1 - row) * w + cx;
				byte t = _data.Terrain[src];
				byte e = _data.Elevation[src];
				if (t == 2 || t == 3)
					continue;

				float x = cx + 0.5f - w * 0.5f;
				float z = row + 0.5f - h * 0.5f;
				float y = CellCenterY(cx, row);
				float r1 = Hash01(cx, row, 1);
				float r2 = Hash01(cx, row, 2);
				float r3 = Hash01(cx, row, 3);

				switch (t)
				{
					case 0:
						if (r1 < 0.16f)
						{
							float s = 0.75f + 0.6f * r3;
							trees.Add(MakeXf(new Vector3(x, y + 1.1f * s, z), r2, new Vector3(s, s, s)));
						}
						break;
					case 1:
						if (r1 < 0.30f)
						{
							float s = 0.6f + 0.12f * Math.Min((int)e, 6) + 0.4f * r3;
							peaks.Add(MakeXf(new Vector3(x, y + 1.5f * s, z), r2, new Vector3(s, s, s)));
						}
						break;
					case 4:
						if (r1 < 0.05f)
						{
							float s = 0.6f + 0.5f * r3;
							rocks.Add(MakeXf(new Vector3(x, y + 0.25f * s, z), r2, new Vector3(s, s * 0.8f, s)));
						}
						break;
					case 5:
						if (r1 < 0.12f)
						{
							float s = 0.8f + 1.0f * r3;
							rocks.Add(MakeXf(new Vector3(x, y + 0.25f * s, z), r2, new Vector3(s, s * 0.9f, s)));
						}
						break;
				}
			}
		}

		_treeMmi.Multimesh = BuildMultiMesh(_treeMesh, trees);
		_peakMmi.Multimesh = BuildMultiMesh(_peakMesh, peaks);
		_rockMmi.Multimesh = BuildMultiMesh(_rockMesh, rocks);
	}

	private static Transform3D MakeXf(Vector3 pos, float yawFrac, Vector3 scale)
	{
		Basis b = Basis.Identity.Rotated(Vector3.Up, yawFrac * Mathf.Pi * 2f).Scaled(scale);
		return new Transform3D(b, pos);
	}

	private static MultiMesh BuildMultiMesh(Mesh mesh, List<Transform3D> xs)
	{
		var mm = new MultiMesh
		{
			TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
			Mesh = mesh,
			InstanceCount = xs.Count,
		};
		for (int i = 0; i < xs.Count; i++)
			mm.SetInstanceTransform(i, xs[i]);
		return mm;
	}

	// ------------------------------------------------------------
	// 城池建模
	// ------------------------------------------------------------

	private void RebuildCities()
	{
		foreach (CityView v in _cityViews)
			v.Node.QueueFree();
		_cityViews.Clear();

		if (_data == null)
			return;

		foreach (CityInfo c in _data.Cities)
		{
			Node3D node = BuildCityNode(c, out Label3D label);
			_citiesRoot.AddChild(node);
			_cityViews.Add(new CityView { City = c, Node = node, Label = label });
		}
	}

	private Node3D BuildCityNode(CityInfo c, out Label3D label)
	{
		float sw = c.SizeW;
		float sh = c.SizeH;
		float wallH = 0.6f + 0.25f * Math.Clamp((int)c.Level, 1, 10);
		float footW = sw * 0.9f;
		float footD = sh * 0.9f;
		bool cap = c.IsCapital;

		var node = new Node3D
		{
			Name = "City_" + c.Name,
			Position = FootprintWorldCenter(c.TopLeftX, c.TopLeftY, c.SizeW, c.SizeH),
		};

		node.AddChild(new MeshInstance3D
		{
			Name = "Platform",
			Mesh = new BoxMesh { Size = new Vector3(sw + 0.3f, 0.12f, sh + 0.3f), Material = _platformMat },
			Position = new Vector3(0f, 0.06f, 0f),
		});
		node.AddChild(new MeshInstance3D
		{
			Name = "Walls",
			Mesh = new BoxMesh { Size = new Vector3(footW, wallH, footD), Material = _wallMat },
			Position = new Vector3(0f, 0.12f + wallH * 0.5f, 0f),
		});
		float roofR = Math.Max(footW, footD) * 0.55f;
		node.AddChild(new MeshInstance3D
		{
			Name = "Roof",
			Mesh = new CylinderMesh
			{
				TopRadius = 0f,
				BottomRadius = roofR,
				Height = 1.2f,
				RadialSegments = 4,
				Material = cap ? _capitalRoofMat : _roofMat,
			},
			Position = new Vector3(0f, 0.12f + wallH + 0.6f, 0f),
			Rotation = new Vector3(0f, Mathf.Pi * 0.25f, 0f),
		});
		if (cap)
		{
			// 都城加一座金色望楼
			node.AddChild(new MeshInstance3D
			{
				Name = "Tower",
				Mesh = new BoxMesh { Size = new Vector3(0.7f, 2.2f, 0.7f), Material = _capitalRoofMat },
				Position = new Vector3(footW * 0.25f, 0.12f + wallH + 1.1f, footD * 0.25f),
			});
		}

		label = new Label3D
		{
			Name = "Label",
			Text = c.Name,
			FontSize = 40,
			PixelSize = 0.03f,
			Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
			NoDepthTest = true,
			OutlineSize = 8,
			OutlineModulate = new Color(0f, 0f, 0f, 0.9f),
			Modulate = cap ? new Color(1f, 0.85f, 0.3f) : new Color(1f, 1f, 1f),
			Position = new Vector3(0f, wallH + 3.0f + sh * 0.2f, 0f),
			Visible = true,
		};
		node.AddChild(label);
		return node;
	}
}
