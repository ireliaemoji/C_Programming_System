# 本机开发工作区

2026-12-18 LOCAL-02 · 唯一开发目录为 `D:/UnityProject/c_program_system`，分支 `codex/local-development`，起点 `6aa2a34`。

仓库 https://github.com/ireliaemoji/C_Programming_System.git 。开始前执行 git status -sb 和 git rev-parse --show-toplevel HEAD。其余工作树仅供历史查阅。根目录旧 Unity 缓存与工程文件不作为入口。

从根目录运行 tools 下的脚本，用 Unity 2022.3.62f3c1 打开 client，后端为 server/CExam.Api。保留现有 .env 与数据库卷。首次运行新版 API 前确认目标库，迁移回归使用隔离合成库。见[任务书](tasks/next-implementation.md)。
