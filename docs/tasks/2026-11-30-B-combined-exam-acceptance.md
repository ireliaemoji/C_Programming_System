# B 机统一验收 账户与混合考试

本阶段同时验收账户迁移、会话、填空题、程序设计题、隔离评测和教师批改。B 机以交接时的 Git 提交为准，使用自己的隔离工程、MySQL 和合成账号。把实际提交、Unity、.NET、Docker 版本和结果写入 [验收模板](../validation/template.md)。

## 接收验收版本

如果收到 Git bundle，在 B 机仓库中运行以下命令。前置提交 `4d7c946` 已在原远端 main。

```powershell
git fetch origin main
git bundle verify "C:/path/combined-exam-acceptance.bundle"
git fetch "C:/path/combined-exam-acceptance.bundle" refs/heads/codex/combined-exam-acceptance
git switch -c b/combined-exam-acceptance FETCH_HEAD
git log -1 --oneline
```

## 启动与账户

1. 分别准备空库和由上一交付版本生成的合成旧库。用 `powershell -ExecutionPolicy Bypass -File tools/start-local.ps1` 启动新版 API，首次启动会拉取固定 GCC 镜像。旧 API 若占用端口，先在 B 机结束旧测试进程或使用独立端口。
2. 核对迁移 002、003 在每个库中各执行一次。旧库用户 ID、角色、带前导零的账号、班级、试卷、答卷和成绩仍可访问。
3. 执行 `powershell -ExecutionPolicy Bypass -File tools/test-accounts.ps1` 和 `powershell -ExecutionPolicy Bypass -File tools/test-business-boundaries.ps1`。用 `.local/mail-outbox` 的合成验证码在 Unity 验证注册、退出、找回密码和重新登录。
4. 保持 Unity 运行，在未截止考试中停止并重启 B 机测试 API。确认客户端补传草稿并能交卷。覆盖失效会话后重新登录，再进入同一答卷。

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

A 机已验证的条目见 [账户验收](../validation/2026-11-30-A-accounts.md) 和 [混合考试验收](../validation/2026-11-30-A-mixed-exam.md)。
