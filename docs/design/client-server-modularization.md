# 客户端与服务端模块化方案

2026-12-01，基线为 `86ca7a1` 加本地名单和名单页解耦改动。现行设计要求一套 Unity 工程覆盖教师和学生，PC 与手机共享业务状态，服务端决定组织权限、考试截止和最终成绩。首版采用单个 ASP.NET Core 应用，按业务组织模块。见 [项目数据与安全边界](system-development-slice.md#数据和安全边界)。

## 耦合审查

| 优先级 | 位置 | 证据与影响 |
| --- | --- | --- |
| 高 | 客户端会话、页面与请求 | `ExamClientDemo` 持有登录状态、页面跳转、业务缓存和考试任务。请求返回 401 时，入口通过 `StopAllCoroutines` 停止全部协程，并逐项清理各页状态。每增加一个异步页面，就要检查这个集中退出路径。 |
| 高 | 客户端账号与学校身份 | 注册、找回密码、身份激活、教师邀约和学生入班仍复用账号表单与模式标志。各流程修改同一批控件和按钮回调。教师名单已经建立独立 View、Presenter 和 API，可用于验证迁移方式。 |
| 高 | 客户端正式答卷 | `Update`、自动保存、revision、草稿合并和交卷反馈集中在页面宿主。考试同步生命周期与显示生命周期交织，界面导航改动也需回归离线草稿和接管。 |
| 中高 | 客户端教师工作台 | `LoadTeacherData` 依次抓取班级、题库和考试，选班直接写入发卷页控件，增改一个列表也可能刷新其他列表。界面聚合跨越了各自的数据所有权。 |
| 高 | 服务端考试存储 | `ExamStore` 的多个分部仍是一个类型。题库、练习、班级、发卷、答卷、人工评分、报表和评测后台任务共享这一入口。模块使用者难以看出所依赖的具体能力。 |
| 高 | 服务端答卷转移与结算 | 手动交卷、部分查询和截止 Worker 路径触发同一结算。发卷与班级纳管、转班、归档通过事务锁排序。两组依赖表达业务规则，需要用明确操作承载，一起回归其原子性和顺序。 |
| 中 | 服务端路由、报表与名单 | `Program.cs` 负责启动同时承载业务 HTTP 路由。成绩报表与练习错题位于同一分部；`SchoolRoster` 同时承担 HTTP、CLI、文件解析和提交事务。按业务用例形成入口可减小改动牵连。 |
| 中 | 服务端评测 Worker | Worker 与 API 同进程，Docker 承担学生程序的运行隔离。评测任务认领和成绩刷新仍通过通用 `ExamStore`。设计文档还列有独立评测进程，是否部署为独立进程由后续评测与发布任务决定。 |

代码入口可对照 [Unity 主控制器](../../client/Assets/Scripts/Infrastructure/ExamClientDemo.cs)、[API 路由](../../server/CExam.Api/Program.cs)、[答卷与结算模块](../../server/CExam.Api/Features/Exams)、[评测 Worker](../../server/CExam.Api/Features/Judging/ProgramJudgeWorker.cs) 和 [名单模块](../../server/CExam.Api/SchoolRoster.cs)。

## 参考项目与取舍

| 项目 | 实际查看内容 | 对本项目的应用 |
| --- | --- | --- |
| 本机 GoodsSort_，`c40744af` | `HomePanelPresenter` 有显示、隐藏与成对监听清理方法，View 负责控件与显示 | 页面 Presenter 明确进入和退出，订阅清理跟随页面生命周期 |
| 本机 SolitairePuzzle_，`afdb5eab` | `GameHomePanel` 通过序列化引用接入 `HomeNavigationBar`、`TaskBarPanel` 等组件 | 复用独立页面 Prefab 和显式组件引用的做法 |
| 本机 TidyRoom，工作区快照 | `TidyRoom.Core.asmdef` 启用 `noEngineReferences`，存储代码在 Infrastructure | 将考试同步判断和 revision 合并规则提取为普通 C# 后，再考虑独立程序集 |
| Unity Open Project | `UIInventory` 绑定库存数据及多个子界面组件 | View 使用可追踪的 Inspector 引用，复杂界面由子组件组合。 [固定提交源码](https://github.com/UnityTechnologies/open-project-1/blob/608eac98df29cd97821a6115cd52dfb9027345b1/UOP1_Project/Assets/Scripts/UI/Inventory/UIInventory.cs) |
| Microsoft dotnet/eShop | `OrdersApi` 注册订单路由，查询和命令有各自代码位置 | 以功能注册 Minimal API 路由，给报表查询和成绩写入明确边界。 [固定提交源码](https://github.com/dotnet/eShop/tree/f75cb1d7f56b6a65dbe0eb578a3e8317a542d6bd/src/Ordering.API) |
| Modular Monolith with DDD | `MeetingsModule` 公开命令和查询入口，模块内有独立实现和测试 | 优先定义模块入口和依赖方向，当前在同一 .NET 项目中落地。 [固定提交源码](https://github.com/kgrzybek/modular-monolith-with-ddd/blob/91c8ef24b4cb6ef558c95d8267fa07d68c7059f8/src/Modules/Meetings/Infrastructure/MeetingsModule.cs) |

参考范围是上述具体结构。客户端采用现有 uGUI 与显式组装。服务端采用 ASP.NET Core 内建依赖注入、Minimal API Route Groups 和 MySqlConnector。

## 目标结构

```text
client/Assets/Scripts/
  App/                      场景组装、角色导航、会话结束
  Features/
    Accounts/               登录、注册、找回
    School/                 身份、邀请、入班、教师名单
    Teacher/                班级、题库、组卷、阅卷与报表
    Exams/                  作答页面、ExamSession、同步和草稿
    Practice/               练习组、解析与错题
  Infrastructure/           HTTP、会话存储、时钟和文件适配
  UI/                       PC / 手机根、通用组件

server/CExam.Api/
  Program.cs                组装、配置、认证和功能注册
  Features/
    Accounts/               会话与账号
    Schools/                名单、身份绑定和教师授权
    Classes/                加入、成员关系、纳管与归档
    Questions/              题库与导入
    Practice/               练习和错题
    Exams/                  发布快照、答卷、会话接管与结算
    Grading/                人工批改及成绩发布
    Reporting/              教师成绩只读查询与 CSV
    Judging/                任务存取、后台 Worker 与 Docker 适配
  Database/                 初始化与已有迁移
```

客户端由应用入口连接 View 与 Presenter。View 负责事件与渲染，Presenter 拥有该页状态，功能 API 持有路由和 DTO。共用 HTTP 负责传输和会话有效性，模块通过路由参数传递班级或考试 ID。正式答卷状态独立于页面进入和退出。现有 PC 与手机场景仍使用各自的序列化 Prefab 绑定。

服务端由功能路由调用该模块的具体操作，操作负责授权和数据库事务。报表通过只读查询拼装考试快照。考试写入共享结算操作，保留 revision、同一答卷唯一写会话、截止锁卷和重复提交结果。发卷与班级管理的排序锁继续覆盖原事务。用户端和 API 使用现有 URL、状态码、JSON 字段和迁移编号完成兼容验证。

## 实施顺序和验收条件

| 阶段 | 切口 | 验收条件 |
| --- | --- | --- |
| 1 | 服务端教师成绩报表完整切片 | 报表路由和只读查询脱离 `ExamStore`。JSON 与 CSV 共享查询。回归教师归属、学生拒绝、缺考、待发布与已发布分数、CSV 表头和公式转义 |
| 2 | 客户端教师工作台的班级和刷新 | 班级、题库、已发考试按页加载。刷新班级只拉班级，选班通过显式参数进入发布页。两套布局复验返回、迟到请求和快速切页 |
| 3 | 客户端账号、学校身份及会话 | 账号与学校身份拆成有独立状态的页面，统一处理会话退出。覆盖登录、找回、邀请码、身份绑定和切换账号后的数据清理 |
| 4 | 两端正式考试与评测 | 客户端提取 `ExamSession`，服务端收口发布和结算操作、逐步缩小评测任务依赖。覆盖重启、断线、接管、截止与交卷并发、评测完成与改分 |

第一阶段选择已有端到端回归脚本的报表作为验证切片。后续阶段以本页的验收条件为准，客户端异步和考试事务按既有交付节奏分批推进。

教师成绩报表已由独立查询和路由提供。后续教师工作台、账号与学校身份、考试会话、服务端结算及评测存储边界均已在本地迁移。见 [报表验收](../validation/2026-12-01-A-reporting-module.md)、[两端模块验收](../validation/2026-12-01-A-client-server-modules.md) 和下方实际运行图。

## 当前框架和运行流程

### Unity 客户端

```mermaid
flowchart TB
    PC["PC 场景与 Prefab"] --> Root["UiRoot / UiLayoutView"]
    Phone["手机场景与 Prefab"] --> Root
    Root --> App["ExamClientDemo<br/>场景接线、路由、HTTP 与协程"]
    App --> Auth["AccountPresenter<br/>登录、注册、找回"]
    App --> School["学校模块<br/>身份、邀请码、入班、教师名单"]
    App --> Teacher["TeacherWorkspace<br/>班级、题库、考试按页刷新"]
    App --> Exam["ExamSession<br/>答卷、时钟、revision、本地草稿"]
    App --> Practice["练习与成绩页面"]
    Auth --> Session["ClientSession<br/>当前用户、角色与令牌"]
    Session --> App
    App --> HTTP["ExamHttpTransport → API"]
    Exam --> Draft["ExamDraftFile"]
    Teacher --> Publish["选中班级 ID → 组卷页"]
```

进入页面时，账号与学校表单由各自控制器管理。学校表单使用独立控件实例，沿用现有表单的布局模板。教师页按入口刷新，使用请求序号和页面版本限制迟到响应。考试页面仍由场景组件驱动，草稿的读取、合并与保存归 `ExamSession`，现有协程负责保存、冲突回查和交卷。

### ASP.NET Core 服务端

```mermaid
flowchart TB
    Unity["Unity 请求"] --> Auth["Program.cs<br/>认证、角色策略与功能路由"]
    Auth --> A["账号与学校模块"]
    Auth --> C["班级模块"]
    Auth --> P["题库与练习模块"]
    Auth --> E["ExamPublication / ExamAttempts"]
    Auth --> G["GradeStore 与只读报表"]
    E --> L["发卷和班级变更共用事务锁"]
    C --> L
    E --> S["ExamSettlement"]
    D["后台截止任务"] --> S
    J["程序评测 Worker"] --> Q["ProgramJudgeStore<br/>认领任务和保存结果"]
    J --> Docker["Docker C 评测"]
    G --> Score["AttemptScore<br/>重算答卷分数"]
    Q --> Score
    A --> DB[("MySQL")]
    P --> DB
    L --> DB
    E --> DB
    S --> DB
    Q --> DB
    G --> DB
```

发卷记录试卷和应考名单。学生打开答卷后，API 校验时间与写入会话并保存带 revision 的答案。手动交卷和后台截止任务共用结算 SQL。评测 Worker 领取已交卷的待评测程序题，评测后按租约写回结果并刷新分数。教师评分与评测结果写回共用分数计算，报表独立读取考试与成绩记录。
