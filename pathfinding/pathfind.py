"""
三国地图寻路：在地形、高度数据上求代价最小路径（A* 算法）。

规则说明见 游戏基础框架.md 第二章“寻路”。

用法示例：
  .venv\\Scripts\\python.exe pathfinding\\pathfind.py --start 104.07,30.67 --end 112.45,34.62
  .venv\\Scripts\\python.exe pathfinding\\pathfind.py --start-cell 60,120 --end-cell 300,200 --out path.csv

坐标：--start/--end 为 经度,纬度（度）；--start-cell/--end-cell 为 格子 x,纬度索引。
"""

import argparse
import heapq
import math
import struct
import sys
from pathlib import Path

ASSETS = Path(__file__).resolve().parent.parent / "assets"

# ---- 地形编码（与 map_terrain.bin 一致）----
PLAIN, MOUNTAIN, WATER, OCEAN, PLATEAU, IMPASSABLE = range(6)
TERRAIN_NAMES = ["平地", "山地", "水域", "海洋", "高原", "不可通行"]
TERRAIN_CODE = {"plain": PLAIN, "mountain": MOUNTAIN, "water": WATER,
                "ocean": OCEAN, "plateau": PLATEAU, "impassable": IMPASSABLE}

# ---- 代价参数：从 pathfinding/path_cost.json 读取（与编辑器共用）----
CONFIG_PATH = Path(__file__).resolve().parent / "path_cost.json"
BLOCKED = {OCEAN, PLATEAU, IMPASSABLE}
PLAIN_BY_HEIGHT = [1.0] * 7
TERRAIN_MUL = {MOUNTAIN: 2.5, WATER: 3.0}
UP_K = 2.0        # 上坡：坡度倍率 = 1 + UP_K * dh²
DOWN_K = 0.15     # 下坡：坡度倍率 = 1 - DOWN_K * |dh|，不低于 DOWN_MIN
DOWN_MIN = 0.4
ALT_K = 0.2       # 海拔：目标格倍率 = 1 + ALT_K * 高度等级
SQRT2 = math.sqrt(2.0)


def load_cost_config(path=CONFIG_PATH):
    """读取代价参数 JSON，更新模块级参数。文件缺失时保持默认值。"""
    import json
    global BLOCKED, TERRAIN_MUL, PLAIN_BY_HEIGHT, UP_K, DOWN_K, DOWN_MIN, ALT_K, SQRT2
    global ENTER_WATER_EXTRA, LEAVE_WATER_EXTRA
    if not Path(path).exists():
        return
    cfg = json.loads(Path(path).read_text(encoding="utf-8"))
    PLAIN_BY_HEIGHT = [float(v) for v in cfg["plain_by_height"]][:7]
    PLAIN_BY_HEIGHT += [1.0] * (7 - len(PLAIN_BY_HEIGHT))
    TERRAIN_MUL = {TERRAIN_CODE[k]: float(v) for k, v in cfg["terrain_multiplier"].items()}
    BLOCKED = {TERRAIN_CODE[k] for k in cfg["blocked_terrain"]}
    UP_K = float(cfg["uphill_k"])
    DOWN_K = float(cfg["downhill_k"])
    DOWN_MIN = float(cfg["downhill_min"])
    ALT_K = float(cfg["altitude_k"])
    SQRT2 = float(cfg["diagonal_cost"])
    ENTER_WATER_EXTRA = float(cfg["enter_water_extra"])
    LEAVE_WATER_EXTRA = float(cfg["leave_water_extra"])


load_cost_config()


class MapGrid:
    """从 assets 读取的地图网格（地形、高度等级）。"""

    def __init__(self, assets=ASSETS):
        self.width, self.height, self.terrain = _read_grid(assets / "map_terrain.bin", b"TRN")
        _, _, elev = _read_grid(assets / "map_height.bin", b"HGT")
        # 高原（高度值 10）按最高等级处理；通常高原格已在 BLOCKED 中
        self.level = [min(e, 6) for e in elev]
        self.lon_min, self.lat_min, self.cell = _read_meta(assets / "map_metadata.json")

    def index(self, x, lat):
        return lat * self.width + x

    def xy(self, idx):
        return idx % self.width, idx // self.width

    def passable(self, idx):
        return self.terrain[idx] not in BLOCKED

    def cell_from_degrees(self, lon, lat):
        x = int(math.floor((lon - self.lon_min) / self.cell))
        y = int(math.floor((lat - self.lat_min) / self.cell))
        return x, y

    def degrees_from_cell(self, x, y):
        return self.lon_min + self.cell * (x + 0.5), self.lat_min + self.cell * (y + 0.5)


def _read_grid(path, magic):
    raw = path.read_bytes()
    if raw[:3] != magic or len(raw) < 8:
        raise ValueError(f"{path.name} 文件头无效")
    w, h = struct.unpack_from("<HH", raw, 4)
    data = raw[8:8 + w * h]
    if len(data) != w * h:
        raise ValueError(f"{path.name} 数据长度不足")
    return w, h, list(data)


def _read_meta(path):
    import json
    meta = json.loads(path.read_text(encoding="utf-8"))
    return float(meta["lon_min"]), float(meta["lat_min"]), float(meta["cell_size"])


def step_cost(grid, a, b, dist):
    """从格 a 移动到相邻格 b 的代价。dist 为直线距离（1 或 √2）。"""
    la, lb = grid.level[a], grid.level[b]
    dh = lb - la
    if dh > 0:
        slope = 1.0 + UP_K * dh * dh
    elif dh < 0:
        slope = max(DOWN_MIN, 1.0 - DOWN_K * (-dh))
    else:
        slope = 1.0
    altitude = 1.0 + ALT_K * lb
    # 平地按目标格高度等级取各自代价；其他地形取地形倍率
    if grid.terrain[b] == PLAIN:
        terrain = PLAIN_BY_HEIGHT[lb]
    else:
        terrain = TERRAIN_MUL.get(grid.terrain[b], 1.0)
    return dist * terrain * slope * altitude


def octile(dx, dy):
    """8 方向启发函数的基础距离。"""
    dx, dy = abs(dx), abs(dy)
    return (dx + dy) + (SQRT2 - 2.0) * min(dx, dy)


def find_path(grid, start, goal):
    """
    A* 求代价最小路径。
    start、goal 为 (x, lat)。返回 (路径列表 [(x, lat), ...], 总代价)；无路可走时返回 (None, inf)。
    """
    sx, sy = start
    gx, gy = goal
    for x, y in (start, goal):
        if not (0 <= x < grid.width and 0 <= y < grid.height):
            raise ValueError(f"坐标 ({x}, {y}) 超出地图范围")
    s = grid.index(sx, sy)
    g = grid.index(gx, gy)
    if not grid.passable(s):
        raise ValueError(f"起点 ({sx}, {sy}) 为{TERRAIN_NAMES[grid.terrain[s]]}，不可移动")
    if not grid.passable(g):
        raise ValueError(f"终点 ({gx}, {gy}) 为{TERRAIN_NAMES[grid.terrain[g]]}，不可移动")

    W, H = grid.width, grid.height
    inf = float("inf")
    best = [inf] * (W * H)
    came = [-1] * (W * H)
    closed = bytearray(W * H)
    best[s] = 0.0

    # 启发函数：每单位距离的最小代价为 DOWN_MIN（平地、下坡、低海拔时取得）
    min_factor = min([1.0, DOWN_MIN] + PLAIN_BY_HEIGHT + [m for t, m in TERRAIN_MUL.items() if t not in BLOCKED])

    def h(idx):
        x, y = grid.xy(idx)
        return min_factor * octile(x - gx, y - gy)

    heap = [(h(s), 0.0, s)]
    neighbors = [(-1, 0, 1.0), (1, 0, 1.0), (0, -1, 1.0), (0, 1, 1.0),
                 (-1, -1, SQRT2), (1, -1, SQRT2), (-1, 1, SQRT2), (1, 1, SQRT2)]

    while heap:
        _, gc, cur = heapq.heappop(heap)
        if closed[cur]:
            continue
        if cur == g:
            break
        closed[cur] = 1
        cx, cy = grid.xy(cur)
        for dx, dy, dist in neighbors:
            nx, ny = cx + dx, cy + dy
            if not (0 <= nx < W and 0 <= ny < H):
                continue
            nb = ny * W + nx
            if closed[nb] or not grid.passable(nb):
                continue
            # 水陆交界：进入或离开水域时，目标格高度不能高于出发格；并附加额外代价
            extra = 0.0
            cur_water = grid.terrain[cur] == WATER
            nb_water = grid.terrain[nb] == WATER
            if cur_water != nb_water:
                if grid.level[nb] > grid.level[cur]:
                    continue
                extra = ENTER_WATER_EXTRA if nb_water else LEAVE_WATER_EXTRA
            ng = gc + step_cost(grid, cur, nb, dist) + extra
            if ng < best[nb]:
                best[nb] = ng
                came[nb] = cur
                heapq.heappush(heap, (ng + h(nb), ng, nb))

    if best[g] == inf:
        return None, inf

    path = []
    cur = g
    while cur != -1:
        path.append(grid.xy(cur))
        cur = came[cur]
    path.reverse()
    return path, best[g]


def describe(grid, path, total):
    """生成简要统计：距离、上坡/下坡/平路步数、经过的地形。"""
    up = down = flat = 0
    terrain_steps = {}
    for (x0, y0), (x1, y1) in zip(path, path[1:]):
        a = grid.index(x0, y0)
        b = grid.index(x1, y1)
        dh = grid.level[b] - grid.level[a]
        if dh > 0:
            up += 1
        elif dh < 0:
            down += 1
        else:
            flat += 1
        t = TERRAIN_NAMES[grid.terrain[b]]
        terrain_steps[t] = terrain_steps.get(t, 0) + 1
    return {"steps": len(path) - 1, "cost": total, "up": up, "down": down, "flat": flat,
            "terrain": terrain_steps}


def main(argv=None):
    p = argparse.ArgumentParser(description="三国地图寻路（代价最小路径）")
    p.add_argument("--start", help="起点 经度,纬度（度）")
    p.add_argument("--end", help="终点 经度,纬度（度）")
    p.add_argument("--start-cell", help="起点 格子 x,纬度索引")
    p.add_argument("--end-cell", help="终点 格子 x,纬度索引")
    p.add_argument("--out", help="把路径逐格写入 CSV 文件")
    args = p.parse_args(argv)

    grid = MapGrid()

    def parse(deg_arg, cell_arg, name):
        if cell_arg:
            x, y = (int(v) for v in cell_arg.split(","))
            return x, y
        if deg_arg:
            lon, lat = (float(v) for v in deg_arg.split(","))
            return grid.cell_from_degrees(lon, lat)
        raise SystemExit(f"缺少{name}坐标")

    start = parse(args.start, args.start_cell, "起点")
    goal = parse(args.end, args.end_cell, "终点")

    try:
        path, total = find_path(grid, start, goal)
    except ValueError as e:
        print("错误：", e, file=sys.stderr)
        return 1

    if path is None:
        print("无可达路径。")
        return 2

    info = describe(grid, path, total)
    lon0, lat0 = grid.degrees_from_cell(*start)
    lon1, lat1 = grid.degrees_from_cell(*goal)
    print(f"起点 格({start[0]}, {start[1]})  {lon0:.3f}°E {lat0:.3f}°N")
    print(f"终点 格({goal[0]}, {goal[1]})  {lon1:.3f}°E {lat1:.3f}°N")
    print(f"总代价 {total:.2f}，步数 {info['steps']}（平路 {info['flat']}，上坡 {info['up']}，下坡 {info['down']}）")
    print("经过地形：" + "，".join(f"{k} {v}" for k, v in info["terrain"].items()))

    if args.out:
        with open(args.out, "w", encoding="utf-8") as f:
            f.write("x,lat,lon,lat_deg,terrain,level\n")
            for x, y in path:
                lon, la = grid.degrees_from_cell(x, y)
                idx = grid.index(x, y)
                f.write(f"{x},{y},{lon:.4f},{la:.4f},{TERRAIN_NAMES[grid.terrain[idx]]},{grid.level[idx]}\n")
        print(f"路径已写入 {args.out}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
