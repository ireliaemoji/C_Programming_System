# B 机统一验收 账户与混合考试

本阶段同时验收账户迁移、答卷接管、填空题、程序设计题、隔离评测和教师批改。B 机以交接时的 Git 提交为准，使用自己的隔离工程、MySQL 和合成账号。把实际提交、Unity、.NET、Docker 版本和结果写入 [验收模板](../validation/template.md)。

## 接收验收版本

从远端取得验收分支，记录 `FETCH_HEAD` 对应的提交。Unity 客户端和 API 应来自同一提交。

```powershell
git fetch origin refs/heads/codex/combined-exam-acceptance
git switch --detach FETCH_HEAD
git log -1 --oneline
```

离线交接也可使用 Git bundle。前置提交 `4d7c946` 已在远端 main。

```powershell
git fetch origin main
git bundle verify "C:/path/combined-exam-acceptance.bundle"
git fetch "C:/path/combined-exam-acceptance.bundle" refs/heads/codex/combined-exam-acceptance
git switch -c b/combined-exam-acceptance FETCH_HEAD
git log -1 --oneline
```

## 启动与账户

1. 分别准备空库和由上一交付版本生成的合成旧库。用 `powershell -ExecutionPolicy Bypass -File tools/start-local.ps1` 启动新版 API，首次启动会拉取固定 GCC 镜像。旧 API 若占用端口，先在 B 机结束旧测试进程或使用独立端口。
2. 核对迁移 002、003、004 在每个库中各执行一次。`/health` 验证数据库及结构就绪，`/health/judge` 单独检查评测配置和固定镜像。旧库用户 ID、角色、带前导零的账号、班级、试卷、答卷和成绩仍可访问。
3. 执行 `powershell -ExecutionPolicy Bypass -File tools/test-accounts.ps1` 和 `powershell -ExecutionPolicy Bypass -File tools/test-business-boundaries.ps1`。用 `.local/mail-outbox` 的合成验证码在 Unity 验证注册、退出、找回密码和重新登录。
4. 保持 Unity 运行，在未截止考试中停止并重启 B 机测试 API。确认客户端补传草稿并能交卷。覆盖失效会话后重新登录，再进入同一答卷。

## 双设备接管和离线计时

1. 使用同一学生账号在设备 A 和设备 B 分别登录。A 先进入限时考试，保存一道题。B 从考试列表进入同一考试，确认答卷 ID 和已保存答案相同。
2. B 接管后，A 尝试保存或手动交卷。API 应返回 HTTP 409，Unity 提示失去写权限并保留未同步草稿。B 可继续保存和交卷。对于缺少 revision 的正式保存，API 应返回 HTTP 400。默认业务边界脚本包含相应的双会话接口用例。
3. 在隔离测试客户端进入限时考试并断网，分别调整客户端系统时钟以及让移动设备休眠后恢复。记录剩余时间和界面锁定行为。以 API 的 UTC 截止时间为准，联网后确认逾期草稿无法写入，服务端按已收到的答案结算。

## 混合出题与作答

1. 教师在题库新建 3 分填空题，可接受答案为分别占一行的 `003` 和 `3`。新建 5 分 C 程序题，设两组用例，输入 `2` 和 `7`，预期输出各为原值。连同已有单选题按题号组入一份不限时试卷，分配给合成学生。发布后修改题库的用例，已发试卷继续按发布时的快照评测。
2. 学生答单选、填写 `003`，程序题输入下方程序。切换题号或退出再进，确认填空和代码回填。再次断线并恢复，检查草稿补传。交卷后重复交卷，检查答卷和评测结果只有一份。另用限时试卷验证截止后停止写入。
3. 教师打开已交答卷并刷新。核对填空得 3 分，程序两组用例均通过，自动得 5 分。另准备多个程序提交，覆盖部分通过、语法错误、非零退出、死循环、输出超限和内存超限。评测未结束时显示待评分。
4. 教师对程序题改为 4 分并写评语，结束考试并开放成绩。学生从成绩页查看代码、逐例结论、5 分自动分、4 分最终分和评语。验证开放前学生接口拒绝回看，开放后拒绝教师继续改分，学生看不到用例原文及预期输出。

```c
#include <stdio.h>

int main(void) {
    int value;
    if (scanf("%d", &value) != 1) return 1;
    printf("%d\n", value);
    return 0;
}
```

另用 B 机隔离实例验证评测积压后重启 API，确认持久任务继续处理。记录 Docker 不可用时的系统错误和人工批改后开放结果。

A 机已验证的条目见 [账户验收](../validation/2026-11-30-A-accounts.md)、[混合考试验收](../validation/2026-11-30-A-mixed-exam.md) 和 [答卷接管验收](../validation/2026-11-30-A-attempt-takeover.md)。

## 2026-12-03 交接

以分支上含迁移 015 的交付提交为本批验收版本，使用同一版 API 与 Unity。先分别启动空库和含原考试、练习记录的隔离旧库，检查已有记录和错题状态，并确认逐次历史从迁移后开始记录。

1. API 复验程序题三种评分模式、无效答卷与报表、练习历史与补传。脚本入口为 `tools/test-program-scoring-modes.ps1`、`tools/test-attempt-validity.ps1`、`tools/test-practice-history.ps1` 和 `tools/test-phase-closeout.ps1`。均接收 `-BaseUrl`，无效答卷脚本还接收 `-FixtureContainer`。认证脚本集中执行触发 HTTP 429 时，待一分钟窗口重置后重试。
2. 在 `SampleScene` 与 `MobileScene` 实际验证教师编辑解析、无效答卷判定与撤回、统一开放、学生回看及客户端导出 CSV。验收时确认无效状态、真实零分、撤销访问和统计口径。
3. 游客下载题包后停止测试 API，重启客户端并离线作答。模拟损坏题包响应，确认原缓存可用。登录学生在练习中掉线并留下未确认记录，重启客户端，用同一账号补传，并以另一账号检查隔离。Android 出包与真机另记结果。

试点邮件采用 [试点任务书](2026-12-03-guest-practice-and-school-pilot.md)。B 机本地验收继续使用合成验证码。

迁移 015 另增加考试治理与账号停用。按 [治理复验](2026-12-03-exam-governance.md#b-机复验)执行，并记录带迁移 015 的实际提交。

## 2026-12-04 B 机复验进度

当前基线为 `4c18dec`。后端回归和迁移证据见 [B 机验收记录](../validation/2026-12-04-B-4c18dec.md)。Unity 授权就绪后，从两套场景端到端操作开始补验，随后执行 Android 真机和实际双设备接管。真实邮件及学校试点沿用试点任务书。

## 2026-12-05 B 机客户端复验进度

Unity 授权已通过。两套场景的连通、账号登录、练习、模拟连接失败后同步交卷、混合考试实际评测、教师开放成绩、学生回看及实际 CSV 有 [PlayMode 证据](../validation/2026-12-04-B-4c18dec.md#2026-12-05-unity-复验)。继续验证学校与班级、治理客户端操作、实际应用重启、真实双设备和 Android 真机。
