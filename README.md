# C 语言考试系统

## 项目协作规则

本项目相关对话开始工作前读取 [AGENTS.md](AGENTS.md)。所有已确认的讨论结论与实际实施，必须同步到 [决定记录](docs/decisions.md)、[实施日志](docs/implementation-log.md) 及对应设计、任务、问题和验收文档；最终聊天回复不能代替文档更新。仓库外对话需显式读取。

## 当前状态

2026-12-31 第三阶段[100 人混合考试及故障演练](docs/validation/2026-12-31-local-84fdc95-recovery.md)本机通过。评测并发 1、2 的清空时间分别为 201.78、110.86 秒，默认仍为 1。[30 人及 60 人复跑通过](docs/validation/2026-12-31-local-84fdc95.md)，60 人首次核分异常的原因仍待查。

2026-12-23 [学校发布、复核保留和班级题包在线授权回归](docs/validation/2026-12-23-local-53159b8.md)通过。[Unity 续期、缓存重启和模拟邮件失败重发](docs/validation/2026-12-23-local-53159b8.md)专项通过。LOCAL-12 两个 Unity 场景与学校业务综合回归通过，第二阶段本机清单完成，真实收件待授权。[本机复跑步骤](docs/tasks/pilot-roadmap.md)。

2026-12-20 新增服务器本机学校管理菜单 `dotnet CExam.Api.dll school-console`，支持开校、教师邀请、名单授权和撤权。见[操作说明](docs/tasks/pilot-roadmap.md)及[本机复验](docs/validation/2026-12-20-local-53159b8.md)。

[正式五阶段方案与启动说明](docs/tasks/pilot-roadmap.md) · 部署基础已实施，默认仍为本地模式。试点入口 tools/start-pilot.ps1 支持 -CheckOnly。

[功能、异常边界与学校试点接入](docs/capabilities-and-pilot.md)

唯一开发目录为 `D:/UnityProject/c_program_system`，分支 `codex/local-development`，起点 `6aa2a34`。 见[工作区](docs/development-workspace.md)和[下一轮任务](docs/tasks/next-implementation.md)。后端构建通过，Docker、隔离库迁移及 API 回归已通过，临时服务已停止。[成绩重判、更正通知和 8 人同步交卷复验](docs/validation/2026-12-19-local-53159b8.md)通过。练习队列跨进程回归步骤见[本机复验](docs/validation/2026-12-19-local-6aa2a34.md)。

### 历史交付（原异机验收安排已取消）


2026-12-08，A 机完成验收分支 `5aa0309` 的 Windows x64 和 Android 同版出包、空库及 021 → 024 升级回归。B 机独立复验与真机安装仍待执行。[A 机同版验收](docs/validation/2026-12-08-A-5aa0309-package.md)

2026-12-07，本地新增考试作答页动态布局与成绩 CSV 导出登记及站内通知，数据库迁移至 024。入口与验证见 [本轮实施状态](docs/tasks/2026-11-30-phase-closeout.md#本轮实施状态)。

2026-12-07，本地试点版本新增迁移 022–023，包含学校及班级题库、七天班级离线题包、成员考试状态筛选、文本练习历史和学校按期清理。启用指定学校的配置与验收范围见 [试点实施状态](docs/tasks/2026-11-30-phase-closeout.md#本轮实施状态)。

2026-12-07，验收分支 `codex/combined-exam-acceptance` 的 `6205707` 已交付登录练习扩展、公开题包校验、成绩统计、自动重判和两套客户端设置。API 启动应用迁移 019–021。评测进程可用 `Judge__Parallelism` 配置并发数，默认 1，范围 1–8。A 机已生成 Android 验收包，手机安装和 B 机对本提交的复验仍待执行。[模块与剩余事项](docs/tasks/2026-11-30-phase-closeout.md#6205707-功能盘点与剩余事项)

2026-12-04，B 机检出验收分支 `4c18dec` 并完成后端回归。空库、旧库 014 → 015、评测和治理 API 通过；Unity 授权已在 12 月 5 日复验通过，PC 和手机场景的登录、练习、混合考试与草稿重试、成绩开放回看和 CSV 通过 PlayMode，Windows x64 已出包。Android 和其余现场交互待验。见 [B 机验收记录](docs/validation/2026-12-04-B-4c18dec.md#2026-12-05-unity-复验)。

本地演示账号：学生 `student / student123`，教师 `teacher / teacher123`。教师账号由 API 首次访问业务接口时幂等创建，仅用于本地测试。

2026-12-01 交付至验收分支 `codex/combined-exam-acceptance` 的范围包括账户、混合考试、练习与报表、学校身份和课程班管理，以及以 `86ca7a1` 为基线的名单迁移 009 与两端模块化。B 机后端验收已执行，客户端待复验。见 [验收交接](docs/tasks/2026-12-01-school-identity-and-class.md#b-机交接)。

2026-12-02 验收分支增加教师成员分页筛选和管理员撤销误绑，API 首次启动应用迁移 010。见 [成员查询与撤销操作](docs/tasks/2026-12-01-school-identity-and-class.md#查看课程班成员与撤销误绑)。

验收分支交付程序题三种评分模式、无效答卷及报表、游客练习与公开题包、单选题解析、账号练习历史同步和 Resend 适配。新版 API 初始化应用迁移 013、014。A 机已完成 API 回归和部分客户端验证，B 机按 [统一验收任务](docs/tasks/2026-11-30-B-combined-exam-acceptance.md#2026-12-03-交接)复验。

验收分支的迁移 015 增加考试作废和成绩更正复核、日志保留、参考率、公开无效说明及账号停用和删除申请。见 [考试治理与账号停用](docs/tasks/2026-12-03-exam-governance.md)。

学校运维已增加一次性密码恢复和班级负责人移交，采用迁移 016–018。删除申请可预览本人记录，管理员批准后由后台清理。命令和数据边界见 [账号与班级管理](docs/tasks/2026-12-03-exam-governance.md#2026-12-07-账号删除与学校管理实施建议)。

第一阶段环境收尾已实施：A/B 使用固定的 MySQL 8.4.9 Docker 镜像、回环端口和各自 `.env` 私密配置；`tools/check-environment.ps1` 默认只读检查，`tools/start-local.ps1` 负责启动项目数据库和本机 API。A/B 的 Docker、API、持久化和 Unity 健康请求均已验证；B 机已验收独立空卷、环境检查、业务权限及 Unity 与真实 API 的考试收尾，见 [合并前验收](docs/validation/2026-11-28-B-merge-acceptance.md)。

本项目是系统级仓库；本机路径和唯一工作区规则见 [唯一开发工作区](docs/development-workspace.md)。客户端与服务端在仓库根目录下同级，旧的 `C:\UnityProject\C_Client` 已删除。

## 目录

- `docs/graduation/`：[毕业设计任务书](docs/graduation/毕设文档/C语言程序设计考试系统的设计与实现_任务书_审校版.docx)与[英文节选及中文翻译](docs/graduation/毕设文档/编程自动评分与反馈工具_英文节选与中文翻译_审校版.docx)。
- `AGENTS.md`：项目对话、实施与文档同步规则
- `docs/decisions.md`：已确认决定、方案替代关系和待确认项
- `docs/implementation-log.md`：每轮实施与验证记录
- `client/`：Unity 客户端（Unity 2022.3.62f3c1）
- `server/CExam.Api/`：ASP.NET Core API（当前目标框架 `net10.0`）
- `docker-compose.yml`：本地 MySQL 8.4.9 配置（仅发布 127.0.0.1）
- `.env.example`：本地 Docker/API 配置示例（不得提交 `.env`）
- `tools/check-environment.ps1`：只读环境检查和可选依赖安装
- `tools/start-local.ps1`：加载 `.env`、启动 Docker MySQL、验证认证查询并启动 API
- `docs/phase1-implementation.md`：第一阶段实施与验收记录
- `docs/issues-and-solutions.md`：问题、原因、处理和剩余动作
- `docs/multi-computer-deployment.md`：本机开发流程、迁移与安全边界
- `docs/tasks/next-implementation.md`：可交给另一个对话窗口的下一轮实施任务书
- `docs/tasks/phase2-minimal-business-loop.md`：账户和混合考试阶段的实施状态与 B 机统一复验步骤
- `docs/design/client-server-design-review.md`：当前客户端和服务端类设计、数据结构及优化建议
- `docs/design/unity-client-decoupling.md`：客户端模块边界、页面生命周期和分阶段迁移方案
- `docs/design/client-server-modularization.md`：两端耦合审查、参考项目、目标结构和迁移验收
- `docs/design/system-development-slice.md`：首个客户端闭环的 API、数据、安全边界和 UI 设计
- `docs/tasks/2026-12-01-school-identity-and-class.md`：[学校身份与课程班级实施方案](docs/tasks/2026-12-01-school-identity-and-class.md)
- `docs/tasks/ui-layer-integration.md`：工程内独立 UI 层首版范围和验收步骤
- `docs/design/client-experience-plan.md`：续考、复查筛选、键盘输入和发布预览的交互说明
- `docs/development-workspace.md`：唯一开发工作区和旧副本处理规则
- `docs/validation/template.md`：独立验收与问题复验模板
- `docs/validation/2026-11-25-workspace-audit.md`：当前工作区改动审查、阶段结论和 B 机交付方式

学生可从首页「学校身份」用学号和个人激活码绑定学校名单。教师可从「教师授权」兑换本校邀请码并创建课程班。绑定学校后，学生可从「学校身份」进入「我的班级」，用班级码预览、确认和查询当前课程班。管理员可用本地命令预检旧班、纳管、转班和归档。发码命令和复验步骤见 [学校身份操作](docs/tasks/2026-12-01-school-identity-and-class.md#本轮操作)。

迁移 009 增加独立的学校开通及名单授权命令。获名单权限的教师可从「班级与成员 → 管理学校名单」预览并导入 CSV、发放个人激活码、补发并纠正未绑定记录。见 [学校名单操作](docs/tasks/2026-12-01-school-identity-and-class.md#本轮操作)。

## 本地启动

推荐流程只使用项目专用 Docker MySQL；不会启动、停止或删除本机已有的原生 MySQL 数据目录。

1. 检查环境：`powershell -ExecutionPolicy Bypass -File tools/check-environment.ps1`
2. 仅缺少 .env 时复制 `.env.example` 为 `.env`，仅在本机设置随机的 `MYSQL_ROOT_PASSWORD` 和 `MYSQL_PASSWORD`；可按需修改 `MYSQL_HOST_PORT`。
3. 缺少必需软件时可执行：`powershell -ExecutionPolicy Bypass -File tools/check-environment.ps1 -InstallMissing`。Unity Hub、Docker Desktop 启动、授权、WSL/虚拟化和系统重启仍可能需要人工完成。
4. 启动数据库和 API：`powershell -ExecutionPolicy Bypass -File tools/start-local.ps1`。脚本等待容器内应用账号认证并执行 `SELECT 1`，再在 `127.0.0.1:5000` 启动 API；重复执行不会覆盖卷、凭据或占用中的健康 API。
5. 检查接口：`http://127.0.0.1:5000/health`。
6. 用 Unity 打开 `client/` 项目并运行 `client/Assets/Scenes/SampleScene.unity`，场景中的 `ApiHealthProbe` 会显示健康检查结果。

停止 API 可执行 `powershell -ExecutionPolicy Bypass -File tools/start-local.ps1 -Stop`，然后执行 `docker compose down` 也可只停止项目容器。不要使用 `docker compose down -v`，以免删除项目卷；不要复制数据库卷或凭据。

`/health` 返回 `200` 表示 API 和 MySQL 均可用；返回 `503` 表示 API 已启动但数据库尚未连接，响应只包含状态字段，不返回内部异常详情。

## 阶段范围

第一阶段只包含基础环境、健康检查和本地数据库启动配置，不包含账号、题库、考试、代码评测和成绩业务。具体状态见 [`docs/phase1-implementation.md`](docs/phase1-implementation.md)。

## 历史验收与业务说明

B 机首次部署见 [2026-11-21 验收记录](docs/validation/2026-11-21-B-dce3fcb.md)，环境工具与考试收尾的复验已通过。账户阶段已实施 ASP.NET Core 身份组件、持久会话、本地邮件验证和 Unity 账户界面。填空题、程序设计题、隔离评测和教师评语并入本阶段。详见 [B 机统一验收任务](docs/tasks/2026-11-30-B-combined-exam-acceptance.md)。

业务层已继续扩展教师题库维护、组卷、学生考试会话、答案保存和客观题交卷评分；接口验证见 [考试业务层验收](docs/validation/2026-11-23-exam-business-slice.md)。

当前业务层还包括教师班级、学生成员、考试时间窗口和学生成绩查询；验证见 [班级考试成绩验收](docs/validation/2026-11-23-class-exam-grade-slice.md)。

Unity `SampleScene` 使用 PC 布局，`MobileScene` 使用手机布局。两端使用预先制作的页面与 Unity 内置 Text/InputField：教师可创建班级、维护成员、可选上传 CSV 或 `.xlsx` 题库并组卷，学生可查看考试、倒计时、自动保存、交卷和查看成绩。TextMeshPro Essentials 不再是运行前置条件。过期/未开始、跨班级和角色越权可用 `tools/test-business-boundaries.ps1` 复验。B 机已经实际启动 Unity 并通过断线、重启和交卷场景，见上述合并前验收。

学生可从首页或导航进入自主练习，每组最多 5 道公开题。登录后可按知识点、难度和收藏筛选，练习单选、填空和自动评分程序题。单选支持解析、账号历史与错题复练。教师可从考试答卷页进入「成绩汇总」并导出 CSV。阶段交付与剩余需求见 [阶段收尾](docs/tasks/2026-11-30-phase-closeout.md)。

PC 和手机登录页提供「游客练习」，可离线答五道内置单选题，也可联网下载公开单选题包。教师可在题库管理中为自己拥有的单选题编辑解析。累计记录与错题保存在本机。学校试点的验证码邮件通过服务端 Resend 配置启用。见 [游客练习与学校试点](docs/tasks/2026-12-03-guest-practice-and-school-pilot.md)。

登录学生可从「自主练习 → 练习历史」查询本人逐次作答。迁移 014 启用后开始记录。已加载题目时遇到断网，客户端会先保存作答并在恢复连接后补传。见 [账号练习同步规则](docs/tasks/2026-12-03-guest-practice-and-school-pilot.md#账号练习同步规则)。

UI 层以 `client/Assets/UI/UiRootPC.prefab` 和 `UiRootMobile.prefab` 组织 2560×1440 与 1080×2160 两套布局。页面与确认框可以从 `Assets/UI/PC` 或 `Assets/UI/Mobile` 直接打开。Unity 的 `CExam/Build/Windows` 和 `CExam/Build/Android` 菜单对应两套启动场景。A 机已有 Windows 构建证据，以及两套布局连接真实测试 API 的多项 PlayMode 记录。Android 已构建，真机体验待验证。见 [平台构建记录](docs/validation/2026-11-30-A-ui-prefab-split.md)与[阶段收尾验证](docs/validation/2026-11-30-A-phase-closeout.md)。

教师在已发布考试中可批改已交卷的单选题。考试结束后，教师确认开放，学生可从成绩页查看自己的答卷与失分明细。见 [批改与回看验收](docs/validation/2026-11-25-grading-review.md)。

考试使用发布时保存的题面、标准答案和分值。客户端截止前可补传待同步草稿，手动交卷等待保存确认；到期后查询服务端自动交卷结果。历史验收任务见 [考试收尾验收](docs/tasks/2026-11-25-B-exam-offline-closeout.md)。

API 启动后可执行 `powershell -ExecutionPolicy Bypass -File tools/test-business-boundaries.ps1`，脚本登录本地演示教师并创建临时学生和班级，验证时间、班级、角色边界和试卷历史一致性。使用预先创建的第二位测试教师时，可在 Windows PowerShell 执行 `.\tools\test-business-boundaries.ps1 -OtherTeacher (Get-Credential)` 补测跨教师班级权限。脚本不会删除数据库卷；测试数据需按本地演示数据清理策略处理。

`/health/judge` 单独检查评测配置和固定 Docker 镜像。使用本轮客户端和 API 时，重新登录的学生从考试列表进入即可接管未交卷答卷。

账户联调请从本地启动脚本开启的回环 API 进入。Unity 登录页提供学生注册及找回密码，验证码写入 Git 忽略的 `.local/mail-outbox` 中的 JSON 文件。可用 `powershell -ExecutionPolicy Bypass -File tools/test-accounts.ps1` 在隔离环境复验。若旧 API 仍在运行，需先重启为本轮构建。同一 Unity 客户端在 API 重启后可继续使用仍有效的会话。升级前签发的旧内存令牌需重新登录一次。

教师可在题库新建或编辑填空题及程序设计题，用题号组入同一份正式试卷。程序题提交完整 C17 程序，评测按标准输入和输出运行。首次使用本地启动脚本会拉取固定的 GCC 镜像。教师可在答卷页刷新逐例结果、保存人工分和评语，考试结束且处理完评测后开放成绩。学生从成绩页回看自己的代码、自动分、最终分和评语。

题库导入模板见 [`docs/templates/question-bank-import.csv`](docs/templates/question-bank-import.csv)。当前采用 Excel 兼容 CSV；题目可见性和考试学生分配由服务端控制，公开练习接口不会返回教师私有题。
