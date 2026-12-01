# 客户端与服务端类设计及数据结构审查

后续模块边界、开源项目对照与实施进度见 [客户端与服务端模块化方案](client-server-modularization.md)。

## 2026-12-01 名单独立页后的结构

当前工作区以 `86ca7a1` 为基线，包含本地名单功能及客户端第一阶段解耦。下面的「名单功能后的结构复核」记录迁移前的状态。

- Unity 的 PC 与手机预制体各自绑定 `SchoolRosterView`，共用 `SchoolRosterPresenter` 和 `SchoolRosterApi`。Presenter 管理预览、签发及进出页面，API 复用旧入口的会话和 HTTP 发送。班级页设置固定入口，名单已脱离登录表单。
- `ExamClientDemo` 仍组装页面、处理会话和导航，并持有考试、练习和教师工作台状态。教师的班级、题库和考试仍统一加载与重绘，`UiLayoutView` 仍以页面数组和集中控件引用管理大部分界面。
- 服务端是单个 ASP.NET Core 应用。`Program.cs` 负责依赖注册及部分路由，账号和学校模块已有各自入口。`ExamStore` 的分部类仍把发卷、答卷、评分、报表、评测任务和部分班级操作集中在同一类型。新的 `SchoolRoster` 也同时承担 HTTP 路由、本地管理命令、CSV 解析和数据库事务。
- 发卷复用班级管理持有的事务锁，以协调发卷和班级变更。手动交卷、部分读取答卷的路径和后台截止任务共享结算逻辑。调整服务端边界时，应把这些业务约束保留在明确的公共操作中，并用并发和重复提交的回归验证保护。

本轮为源码审查。名单独立页的运行证据见 [A 机名单页解耦验证](../validation/2026-12-01-A-roster-decoupling.md)。

### 整体调用流程

```mermaid
flowchart TB
    U["学生与教师"] --> V["Unity PC / 手机预制体"]
    V --> A["ExamClientDemo<br/>启动、会话、导航与多数页面逻辑"]
    A --> C["考试时钟与本地草稿"]
    A --> P["名单 View → Presenter → SchoolRosterApi"]
    A --> H["共享 HTTP 发送"]
    P --> H
    H --> R["ASP.NET Core<br/>路由、认证与角色校验"]
    R --> S["账号、学校身份、名单与入班模块"]
    R --> E["ExamStore<br/>题库、发卷、答卷、评分与报表"]
    B["到期结算任务"] --> E
    J["程序评测任务"] --> E
    J --> D["Docker C 程序评测"]
    S --> M[("MySQL")]
    E --> M
```

服务端建议在单个 ASP.NET Core 应用中逐步明确模块边界。可先从教师成绩汇总和 CSV 导出入手，将报表的只读查询和格式化从 `ExamStore` 拆出，复验教师权限与统计口径。随后把手动交卷、按需触发结算的查询和后台截止任务依赖收口到同一结算服务。发卷与班级变更须继续共享事务锁，保证发布时的学生分配快照与班级变更有明确顺序。以上为源码审查后提出的建议。

## 2026-12-01 名单功能后的结构复核

本次静态复核基于 `86ca7a1` 与本地迁移 009、教师名单改动。

- Unity 的 `SampleScene` 与 `MobileScene` 分别连接 PC 和手机预制体。两套布局都由 `UiRoot` 与 `UiLayoutView` 绑定，业务共用 `ExamClientDemo`。该组件及其分部类持有会话、页面、考试、名单、练习和成绩状态。HTTP 发送、考试时钟和草稿存储已有单独实现。
- 名单功能借用登录表单。它改写通用账号输入框的内容类型、长度和可编辑状态，复用 `accountBusy`，借助 `schoolIdentityForm` 和 `schoolRosterForm` 决定按钮分支。离开名单页时，`ResetSchoolIdentity` 再调用名单的清理逻辑恢复控件。登录、学校身份页和名单页因此共享状态和退出路径。
- 教师数据加载一次依次请求班级、题库和考试，统一刷新三个列表。选中班级还会同步更新发布表单的班级字段，并重绘三个列表。名单入口由这一公共刷新方法插入班级列表。
- 服务端由 ASP.NET Core Minimal API 注册路由与依赖，`ExamDatabase` 管理 MySQL 初始化和迁移。账号、学校身份、教师授权、名单、课程班加入与管理各有独立实现。名单权限、冲突校验、签发和审计由服务端处理。`ExamStore` 仍承载题库、课班、发卷、作答、评分和报表，后台任务负责截止结算和 Docker C 程序评测。

下一步建议优先为名单提供独立页面组件和流程状态，沿用现有预制体机制。公共入口负责会话、导航和发送请求。教师页的班级、题库和考试按页刷新，保留选班回填发布表单的既有交互。服务端现有模块可继续使用，后续调整考试存储时应保留发卷、交卷和评分的事务边界。

具体的模块目录、依赖规则、页面生命周期和迁移验收见 [Unity 客户端解耦方案](unity-client-decoupling.md)。

审查基线为 `4738c96`，日期为 2026-11-30。本次核对源码、迁移和需求记录。空库、旧库、账户续考和混合考试正常流程的运行证据沿用既有 A 机记录。本文指出的跨设备、时钟回拨和高频输入边界来自静态审查，仍需运行验证。 [A 机账户验收](../validation/2026-11-30-A-accounts.md) · [A 机混合考试验收](../validation/2026-11-30-A-mixed-exam.md)

**结论**　当前架构适合本地毕业设计演示和本阶段的混合考试流程。Unity 负责交互与草稿，服务端负责权限、截止、题卷快照、评分和发布，MySQL 持久化权威状态。主要设计债集中在客户端控制器、数据库初始化和跨设备写入规则。现有数据模型足以覆盖单选、填空和 C 程序题，继续扩展题型或部署多实例前应先明确这些边界。

## 客户端类设计

| 类或数据对象 | 实际职责 | 设计判断 |
| --- | --- | --- |
| `UiRoot`、`UiLayoutView`、`UiAssets` | 加载并切换 PC 与手机预制体，保存控件和资源引用，切换页面及分发状态文案 | 视图与业务数据的边界清晰。PC 和手机共用业务状态。可把日益增长的表单引用按页面聚合。 |
| `UiDesignFit`、`UiSafeArea`、`UiList`、`UiListItem` | 缩放、安全区与动态列表模板渲染 | 职责集中，应沿用。 |
| `ExamClientDemo` | 从 SampleScene 启动，持有登录态、导航、教师编辑和批改、考试计时、网络请求、重试和页面切换 | 功能完整，变化原因过多。失效会话、退避、题号切换和异步 UI 回调彼此耦合。 |
| `ExamClientQuestionEditor.cs` | 增加题型配置、程序用例编辑、文本答案写入和题号状态 | 文件分开后仍编译成 `ExamClientDemo`，仍可直接修改控制器的所有状态。 |
| `ExamDraftFile`、`PendingExamAnswer` | 按 API、账号、考试及答卷命名本地 JSON，保存题号、答案和 revision，使用临时文件替换 | 文件持久化边界清晰。草稿与服务端的合并逻辑留在控制器，适合抽为可单测的考试状态。 |
| 私有 DTO 与 `ApiHealthProbe` | DTO 映射 HTTP JSON，探针显示健康状态 | 独立传输 DTO 有利于防止评分细节误入学生端。建议将正式作答、阅卷、题库编辑各自的 DTO 集中到相应接口契约。 |

依据 [ExamClientDemo](../../client/Assets/Scripts/Infrastructure/ExamClientDemo.cs) · [题目编辑分部](../../client/Assets/Scripts/Infrastructure/ExamClientQuestionEditor.cs) · [草稿文件](../../client/Assets/Scripts/Infrastructure/ExamDraftFile.cs) · [UiLayoutView](../../client/Assets/Scripts/UI/UiLayoutView.cs)

## 服务端类设计

| 类或文件 | 实际职责 | 设计判断 |
| --- | --- | --- |
| `Program.cs`、`AccountEndpoints` | 注册依赖和认证策略、映射路由、校验 HTTP 输入、返回状态码。本地账户路由还写开发邮件文件 | 入口与权限策略可追踪。账户路由已经独立，业务增加时可按题库、正式考试、成绩三组整理其他路由。 |
| `AccountAuthentication`、`AccountPasswordHasher`、`AccountStore` | Bearer 认证和角色声明、旧密码校验及升级、注册与会话、验证码及撤销 | 账户边界清楚。账户存储经 `ExamStore.EnsureSchemaAsync` 初始化数据库，迁移适合移到独立启动组件。 |
| `ExamStore` | 初始化和迁移、题库、班级、发卷、答卷、截止、评分事务、成绩发布和评测任务存取 | SQL 能直接表达数据库约束和事务。类的职责过宽，`partial` 只区分源码文件。优先拿出迁移与初始化，保留考试状态和分数的一致性事务。 |
| `ExamQuestionTypes`、`QuestionImportService` | 题型校验、填空匹配、JSON 定义，CSV/XLSX 单选导入 | 导入独立。题型数较少时枚举式分支足够。后续可集中题型载荷和状态值的校验，保留既有 JSON 名称和迁移默认值。 |
| `ExamDeadlineWorker`、`ProgramJudgeWorker`、`DockerProgramJudge` | 到期结算，领取及恢复评测任务，隔离编译运行并返回判题结果 | 调度、执行和持久化边界清晰。当前单 Worker 适合本地验证。部署前应明确评测可用状态以及积压、停机和系统错误的处理。 |

依据 [Program.cs](../../server/CExam.Api/Program.cs) · [AccountStore](../../server/CExam.Api/AccountStore.cs) · [ExamStore](https://github.com/ireliaemoji/C_Programming_System/blob/4738c96/server/CExam.Api/ExamApi.cs) · [ExamProgramJudging](https://github.com/ireliaemoji/C_Programming_System/blob/4738c96/server/CExam.Api/ExamProgramJudging.cs) · [DockerProgramJudge](../../server/CExam.Api/DockerProgramJudge.cs)

## 数据结构与不变量

```mermaid
erDiagram
    APP_USERS ||--o{ CLASS_MEMBERS : joins
    CLASSES ||--o{ CLASS_MEMBERS : has
    APP_USERS ||--o{ ACCOUNT_SESSIONS : authenticates
    APP_USERS ||--o{ EXAM_ASSIGNMENTS : receives
    EXAMS ||--o{ EXAM_ASSIGNMENTS : assigns
    QUESTIONS ||--o{ EXAM_QUESTIONS : copied_into
    EXAMS ||--o{ EXAM_QUESTIONS : snapshots
    EXAMS ||--o{ EXAM_ATTEMPTS : receives
    APP_USERS ||--o{ EXAM_ATTEMPTS : submits
    EXAM_ATTEMPTS ||--o{ EXAM_ANSWERS : contains
    EXAM_ATTEMPTS ||--o{ EXAM_GRADE_OVERRIDES : overrides
    EXAM_ATTEMPTS ||--o{ EXAM_GRADE_HISTORY : audits
```

| 数据层 | 结构与约束 | 判断 |
| --- | --- | --- |
| 账户 | `app_users` 的数值主键和字符串用户名，`account_emails` 绑定唯一邮箱，`account_sessions` 保存令牌摘要和有效期，验证码按用户及用途唯一 | 旧用户 ID 与考试外键延续合理，前导零得以保留。独立的组织、学号与名单验证尚缺，用户名不能直接充当受核验的学号。 |
| 题库与试卷 | `questions` 保存可编辑题库，`exam_questions(exam_id,question_id)` 固定题型、题面、选项、分值与 JSON 定义 | 发布快照正确。JSON 适合随题型整体保存与读取的配置。题型配置进入结构化筛选或引入更多变体时，再评估收紧约束和独立数据表。 |
| 分配、答卷及答案 | `exam_assignments(exam_id,user_id)` 和 `exam_attempts(exam_id,user_id)` 唯一，`exam_answers(attempt_id,question_id)` 唯一。答案分别保存选项、文本和 revision | 约束能确保一人一卷及一题一行。答案和快照是否属于同卷由保存 SQL 校验。唯一答卷约束本身无法限制同一账号的多设备写入。 |
| 评测、人工分及发布 | `exam_answers` 保存自动分、判题状态、逐例结果及任务租约。人工分覆盖表保存当前分与评语，历史表追加教师和时间，`exam_attempts.total_score` 汇总有效分，考试控制是否已发布 | 保留了原始作答和自动评分，支持追溯。待评分、系统错误、已评分及已发布应持续按各自语义表达。当前将任务状态放在答案行内，适合一份提交仅有一轮评测。引入重判、结果历史或并行 Worker 时，再拆独立评测任务。 |
| 初始化和迁移 | `001_exam_core.sql` 作为初始结构对照，API 仍用内嵌 DDL 补列和回填。002、003 由 `schema_migrations` 记录，003 的若干列由 C# 补齐 | 现有空库与旧库已验收。完整结构依赖 API 启动路径，建议统一版本、启动锁和就绪检查，减少重复描述和多实例竞争。 |

依据 [初始结构](../../server/CExam.Api/Database/001_exam_core.sql) · [账户迁移](../../server/CExam.Api/Database/002_accounts.sql) · [评分快照和历史迁移](../../server/CExam.Api/Database/003_exam_question_types.sql) · [运行时补列](https://github.com/ireliaemoji/C_Programming_System/blob/4738c96/server/CExam.Api/ExamApi.cs#L226)

## 需求覆盖

| 需求 | 审查结论 |
| --- | --- |
| 本阶段正式考试 | 角色授权、班级和考试分配、三种题型、版本快照、保存与交卷、隔离评测、人工改分和发布回看均有实现。既有 A 机真实链路验证通过。 |
| 账户与续考 | 本地邮箱验证、找回、会话持久化和单客户端断线续考有 A 机证据。完整方案中的管理员授权、学校名单和正式邮件属于后续范围。 |
| 多设备与计时 | 单一答卷和按版本拒绝旧写入已实现。完整需求 EXAM-08 要求新设备接管后旧设备失去写权限，当前缺这条规则。客户端使用校准后的设备墙钟，离线拨钟和系统休眠的界面行为需单独验证。 |
| 题库和评分扩展 | 当前填空为配置可接受答案的文本匹配，程序题固定标准输入输出和自动分加人工覆盖。独立试卷模板、题型级纯人工评分模式、学生自主练习、错题、考试事件日志和成绩统计尚未构成完整需求中的闭环。 |

完整需求对照见工作区的《C语言考试系统_需求分析与子系统设计.md》中 S01–S09 和 EXAM-08。本阶段交付口径见 [B 机统一验收任务](../tasks/2026-11-30-B-combined-exam-acceptance.md)。

## 本轮落实

- 数据库迁移 004 给进行中的答卷记录最近一次主动进入考试的登录会话摘要。接管保留答卷 ID 和已落库答案，旧会话的自动补传和手动交卷被拒绝。会话绑定只作用于在答卷上的写入权限，恢复或重新登录后从列表主动进入即可取得写权限。正式答案接口要求正整数 revision。
- Unity 使用统一的 HTTP 发送路径，考试倒计时校准后使用单调计时增量，界面回调按队列执行。答题草稿的合并和页面业务编排仍由考试控制器负责。
- 数据库准备提取到 `ExamDatabase`，基础表、兼容补列、版本迁移和种子共用同一数据库锁。API 和账户存储使用同一准备入口。评测可用性通过独立接口检查配置和 Docker 镜像。
- UI 借鉴 Solitaire 的 `GameHomePanel.prefab` 固定控件与锚点，以及 `TaskBarWindowLayout` 在安全区内统一缩放的设计。这里分别落实为 `UiRoot.prefab` 的 PC 和手机基准，以及 `UiSafeArea`、`UiDesignFit`。参见 [预制体基准布局](ui-prefab-reference-layout.md) 和 [本轮验收](../validation/2026-11-30-A-attempt-takeover.md)。

## 基线上的优化建议

1. **优先补齐跨设备写入规则。** 开考和保存只绑定用户与答卷，多个同账号登录会话可操作同一答卷。且 `Revision` 可省略，服务端会生成下一版本，失去了客户端版本比较的保护。为正在作答的答卷增加写入代际或租约，设备重新接管时轮换，把保存和交卷都绑定到当代写入会话。核对既有旧调用方后收紧缺省 revision，验收覆盖两设备接管、旧端补传和重复交卷。 [开考和保存](https://github.com/ireliaemoji/C_Programming_System/blob/4738c96/server/CExam.Api/ExamApi.cs#L579) · [版本处理](https://github.com/ireliaemoji/C_Programming_System/blob/4738c96/server/CExam.Api/ExamApi.cs#L684)
2. **收口 Unity 的考试状态和网络结果。** 通用请求方法与答案上传、文件导入各持有网络处理。单槽位 `QueueUi` 遇到已有回调会跳过后到动作，普通刷新和不可丢失的考试状态切换应有明确策略。可先抽出统一 HTTP 结果处理与一套考试会话状态，单测 revision、草稿合并和页面切换。倒计时使用服务端时间加单调计时增量，恢复连接后重新校准。文本每次变更同步刷整份草稿的成本先测实际输入延迟，再决定批写间隔和退出刷新策略。 [请求和界面队列](../../client/Assets/Scripts/Infrastructure/ExamClientDemo.cs#L782) · [倒计时](../../client/Assets/Scripts/Infrastructure/ExamClientDemo.cs#L840) · [草稿写入](../../client/Assets/Scripts/Infrastructure/ExamDraftFile.cs#L35)
3. **统一迁移和就绪边界。** 将初始化、补列、种子从 `ExamStore` 移到同一启动入口，保留现有迁移编号及历史数据。当前数据库命名锁只覆盖版本迁移，前面的兼容补列仍靠进程内互斥。对需要评测的环境，另展示评测配置和 Worker 就绪情况，以免把数据库已连接误判为评测可用。验收覆盖空库、旧库和并发启动。 [初始化](https://github.com/ireliaemoji/C_Programming_System/blob/4738c96/server/CExam.Api/ExamApi.cs#L20) · [命名锁](https://github.com/ireliaemoji/C_Programming_System/blob/4738c96/server/CExam.Api/ExamApi.cs#L205) · [健康接口](../../server/CExam.Api/Program.cs#L46)
4. **按后续需求演进模型。** 有重判或并行评测需求时，再引入独立有版本的任务和结果。接入学校名单时，用组织范围内的学生身份来表达学号和正式班级关系。接入统计时，沿用已发布成绩和人工修改历史，先明确缺考、待评分及系统错误的统计口径。
