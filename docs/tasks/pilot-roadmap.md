# 学校试点正式实施方案

2026-12-19 LOCAL-08。用户确认采用五阶段方案。以下顺序适用于后续开发，前期 P0–P3 和原型阶段编号仅供追溯。确认技术路线不等于批准具体供应商、费用、联网或真实数据处理。

| 阶段 | 交付与验收 | 当前状态 |
|---|---|---|
| 1 部署基础 | 双端共用服务地址、环境隔离、试点模板和启动预检、演示账号防护、登录限流拆分 | 已实施，本机验证见[记录](../validation/2026-12-19-local-53159b8.md)。真实校园网络和证书待验 |
| 2 学校使用 | 真实邮件验证与找回，管理员界面、教师授权、名单绑定、班级题包续权撤权、同校导出及删号和到期通知 | [本机菜单、授权与通知回归](../validation/2026-12-20-local-53159b8.md)通过。[正常发布、复核保留和题包在线授权](../validation/2026-12-23-local-53159b8.md)通过。同日 LOCAL-11 通过客户端缓存和模拟邮件测试，LOCAL-12 双场景撤权、重新授权和学校业务综合复验通过。本机清单完成，待真实邮件验证与找回 |
| 3 考试可靠性与容量 | 分档混合考试、评测积压、故障恢复与现场处置 | [30 人通过，60 人首次失败、复跑通过](../validation/2026-12-31-local-84fdc95.md)，[100 人及本机演练通过](../validation/2026-12-31-local-84fdc95-recovery.md)。试点主机待验 |
| 4 客户端体验 | Windows 窗口拖动状态不丢，Android 安装、触屏软键盘、代码编辑、切后台重启、屏幕安全区 | 已有布局批检，待实际设备验证 |
| 5 部署交付 | 专用主机、受信证书、定时备份及恢复、监控告警、现场模拟考试、师生操作手册和管理员故障手册 | 待校方提供资源并确认运维责任 |

## 第三阶段复跑

在仓库根目录使用 .NET 10、Python 3.10+，完整验收需本机 Docker Linux 引擎、mysql:8.4.9 和 DockerProgramJudge.cs 指定的 GCC 镜像。脚本创建独立临时库和回环 API，保留默认限流，评测并发设为 1。无需启动日常服务。

```powershell
dotnet build server/CExam.Api -c Release
python -u tools/test-mixed-exam.py --students 30
```

按 30、60、100 人依次修改 `--students`。脚本默认评测并发 1，对照测试可加 `--parallelism 2`，仅作用于该次临时 API。完整通过须出现 PASS full mixed exam。核对交卷后首次积压数、从发起交卷到观察到清空的秒数（约每秒轮询）、三类评测结果（30 人各 10，60 人各 20，100 人全对 34、全错 33、部分正确 33）和师生分数。900 秒为脚本等待上限，性能合格线待确认。

仅检查本机非编译流程时使用 `python -u tools/test-mixed-exam.py --native-check`，需 PATH 中已有 mysqld、mysql 和 mysqladmin。使用新临时数据目录、随机端口和密码，依次运行待评测与教师评分两场。此模式退出 0 仅代表部分检查通过。

### 故障演练和现场处置

在本机 Docker 环境执行 `python -u tools/test-mixed-exam.py --recovery`。只对脚本创建的容器、API 进程和合成答卷注入故障。第一次考试模拟 Docker 无响应并通过教师接口重判。第二次在保存中途断开 HTTP 连接，暂停临时 MySQL，重启 API 后重试保存，由教师结束考试。在评测任务已领取时终止临时进程，重启后确认未提前领取。脚本仅在该临时库内将单条租期推进到期，检查恢复后的成绩。通过标志为 PASS recovery drills。不要在正式库执行演练或调整租期。

| 现场现象 | 处理和复核 |
|---|---|
| 保存未确认、API 中断 | 保留本机未同步内容，恢复后核对服务器答卷和最新版本。截止前按同版本同内容重试，遇到版本冲突先核对，不覆盖较新答案。截止后按服务端收到的内容结算，记录受影响场次交教务复核。 |
| 数据库不可用 | 管理员恢复数据库连接，确认 /health 返回 200 且 database 为 ok，再让学生核对草稿。记录中断时段和受影响范围，由教务决定是否延时或补考。 |
| 评测长时间 Pending | 检查 /health/judge、在途任务和队列变化。进程异常退出后，已领取任务可能等待原 10 分钟租期届满。到期后仍无进展时查服务和 Docker 日志，暂停发布。 |
| SystemError | 恢复 Docker 和固定镜像，教师在发布前填写原因并重判。核对审计前后状态、分题得分和总分，仍异常时保留证据交管理员。队列清空后仍须检查未处理错误。 |

## 阶段 1 操作

- 本地开发沿用根目录 tools/start-local.ps1，保留当前 .env 和卷。客户端唯一配置为 client/Assets/Resources/CExamEndpoint.txt，默认一行 `Local http://localhost:5000`。切换前同步未上传的草稿和练习，服务地址参与本机缓存分区。旧包仍需重新构建。
- 试点客户端用一行 `Pilot https://exam.example.edu` 替换，域名改为授权地址，不含路径、凭证、查询或片段。构建前检查语法，实际域名和证书必须由发布人核对。两场景业务及健康请求共用配置，无运行时任意输入框。
- 服务器从根目录执行 `dotnet publish server/CExam.Api -c Release -o .local/publish`。按[环境变量模板](../../.env.pilot.example)由服务管理器注入，模板不自动加载。使用独立空库和具备初始化迁移权限的非 root 用户，移除本地发件箱，配置 Resend 和绝对 PFX 路径。模板只监听回环。经授权才改为校园网服务地址。
- PowerShell 7 执行 `pwsh -File tools/start-pilot.ps1 -CheckOnly`。只读预检检查单个 HTTPS 端点、证书私钥及时间、邮件配置、数据库连通性与保留演示用户名。不会迁移或发信。保留名 student 和 teacher 不可在试点注册，已有这些账号的库须单独审查，不自动删除。预检不验证证书信任链、主机名、邮件密钥有效性、评测镜像或迁移权限。
- 预检通过且获准部署后，用 `pwsh -File tools/start-pilot.ps1` 前台运行，或由服务管理器在发布目录启动 `dotnet CExam.Api.dll`，两者均须显式设置 Deployment__Mode=Pilot。可用 -PublishDir 指向其他发布目录。启动可能迁移目标库，先完成备份。检查 HTTPS 下 /health 与 /health/judge，再执行真实客户端和收件验证。停止前台服务用 Ctrl+C。禁止将本地启动脚本作为生产入口。
- 回归测试在本机执行 `python tools/test-pilot-deployment.py`，需要上述发布目录、Docker、OpenSSL 和 PowerShell 7。生成临时证书、模拟发件参数和内存 MySQL。无需真实邮箱或系统根证书安装。详见[接入说明](../capabilities-and-pilot.md)。

## 阶段 2 · 本机学校管理

2026-12-20 LOCAL-09。仅授权服务器操作者使用，依赖服务端配置和数据库权限，非学生客户端功能。按阶段 1 配好服务环境，确认目标库，切勿在未授权环境操作。发布目录执行 `dotnet CExam.Api.dll school-console`，本地开发可在仓库根执行 `dotnet run --project server/CExam.Api --no-launch-profile -- school-console`。需要显式提供 ConnectionStrings__Default，命令不会自动加载 .env。首次确认管理操作可能初始化数据库。

1. 核对模式、服务器和库名。选 1 输入学校名称开通。输入 YES 确认，其他输入取消。每次执行一项。
2. 管理员选 2 为已注册的候选教师签发邀请码，私下交付，勿保存终端输出。教师在客户端兑换；重新签发会替换旧的未兑换码。
3. 管理员选 3 授予已兑换的本校教师名单管理权限，选 4 收回。收回不删除教师、班级、名单或历史成绩。命令行等效操作为 `school-admin revoke-roster <学校> <教师账号>`。
4. 其余名单预检、补发与身份纠错按[学校身份流程](2026-12-01-school-identity-and-class.md)执行。

## 阶段 2 · 本机综合回归

从仓库根目录运行，需 Docker、Python 3.10+、.NET 10 SDK 和已授权的 Unity 2022.3.62f3c1。选用 .local 下全新的项目副本，不复用日常编辑目录。脚本只在设置 CEXAM_TEST_UNITY 时运行场景，缺少变量时仅执行 API 回归。完整复验须看到两个场景各自的 PASS。

```powershell
dotnet build server/CExam.Api
$env:CEXAM_TEST_UNITY = 'C:/Program Files/Unity 2022.3.62f3c1/Editor/Unity.exe'
$env:CEXAM_TEST_PROJECT = ".local/school-$([guid]::NewGuid().ToString('N'))/client"
New-Item -ItemType Directory $env:CEXAM_TEST_PROJECT -ErrorAction Stop
Copy-Item client/Assets,client/Packages,client/ProjectSettings $env:CEXAM_TEST_PROJECT -Recurse
Copy-Item tools/SchoolSceneCheck.cs "$env:CEXAM_TEST_PROJECT/Assets/"
python -u tools/test-grade-notices.py
```

脚本使用临时 MySQL 和随机回环端口。学生断网通过切换到未监听的本机端口模拟，教师仍可经授权接口更改下载权限。场景在编辑器 Play Mode 中触发已启用按钮的事件，日志保存在副本上级目录。不要提交日志或复制测试入口到正式客户端。正式收件需要另行授权，模拟邮件测试沿用阶段 1 的 test-pilot-deployment.py。
