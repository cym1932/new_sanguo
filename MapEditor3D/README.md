# 三国地图编辑器 3D（MapEditor3D）

与 `MapEditor/`（2D 版）并列的独立 Godot 4.7 C# 项目，不修改 2D 版。
以 RTS 风格俯视视角显示地形与高度，地形装饰与城池为程序化生成的模型。

## 运行

用 Godot 4.7 .NET 版打开 `MapEditor3D/project.godot`，或命令行 `dotnet build MapEditor3D.csproj`。
数据默认读取 `../assets`（与 2D 版相同的地图文件），保存也写回该目录。

## 操作

| 操作 | 方式 |
| --- | --- |
| 左键 | 当前工具（查看 / 地形画笔 / 高度画笔 / 新建城池） |
| 右键拖动 | 平移 |
| 中键拖动 | 旋转视角与俯仰 |
| WASD / 方向键 | 平移 |
| Q / E | 旋转 |
| 滚轮 | 缩放 |

## 模型说明

- **高度**：7 个高度等级映射为地面高度（`LevelHeights`），高原（10）为平顶高台，
  水域与海洋低于 0 平面，并由半透明水面覆盖。
- **地形装饰**（`Map3DRoot.Build.cs`）：平原随机树木（圆锥）、山地山峰（锥体，随等级放大）、
  不可通行与高原边缘岩石（球体）。装饰位置由格子坐标确定性随机生成，不会每次变化。
- **城池**：底座 + 城墙（高度随等级）+ 屋顶；都城为金色屋顶并加望楼；近景显示城名。

## 目录

```
MapEditor3D/
├── project.godot / MapEditor3D.csproj / global.json / nuget.config
├── scenes/Map3D.tscn          主场景（挂载 Map3DRoot）
└── src/
    ├── MapData.cs             数据层（与 2D 版相同的二进制读写，仅命名空间不同）
    ├── Map3DRoot.cs           相机、输入、拾取、编辑逻辑
    ├── Map3DRoot.Build.cs     地形网格、碰撞高度场、装饰物、城池建模
    └── Map3DRoot.Ui.cs        左侧控制面板
```

## 坐标约定

- 1 世界单位 = 1 格（0.05°）；地图中心在原点。
- 格子 `(cx, row)` 的角点坐标为 `(gx - W/2, 高度, row - H/2)`，北在 -Z、南在 +Z；`row = H - 1 - lat`。
- 地形网格与 `HeightMapShape3D` 使用相同的角点高度，射线拾取即可得到格子。
