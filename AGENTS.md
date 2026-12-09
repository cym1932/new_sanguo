# 协作约定

## Git

- 每轮开发/执行完成后，执行一次 `git add` + `git commit`，提交说明写清本轮改动。
- **不要回滚用户直接进行的修改或用户自己的提交**。
  - 禁止使用 `git reset --hard`、`git checkout -- <file>`、`git restore`、`git revert` 等方式覆盖用户改动。
  - 不要改写历史（`git commit --amend`、`git rebase` 等）除非用户明确要求。
- 如遇冲突，先保留用户改动并询问，不要擅自丢弃。
- 远端仓库：`new_sanguo`（GitHub）。配置好账号后，每轮提交完成后执行 `git push`；
  网络或登录不可用时说明原因并跳过推送，不要删除或重建远端仓库。

## 目录

- `MapEditor/`：Godot C# 地图编辑器，纳入 git。
- `tools/`：地图生成、海拔抓取、校验等辅助脚本；内容由 `tools/.gitignore` 排除。
- `assets/`：地图数据、源数据、音频、备份；内容由 `assets/.gitignore` 排除。
- `Godot_v4.7.2-stable_mono_win64/`：本地 Godot 引擎，不纳入 git。
- `.venv/`、`.dsh-pyenv/`：本地 Python 环境，不纳入 git。

## 脚本运行

`tools/` 下的脚本在启动时会自动把工作目录切换到 `../assets`，因此可直接运行：

```powershell
.venv\Scripts\python.exe tools\generate_map_v7.py
```
