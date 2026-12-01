# A 机学号与激活码绑定验证

2026-12-01。基于 `dc2be6d07d42f3db5b0f85ffca464a74488f0731` 加本地学校身份改动验证。Windows，.NET SDK 10.0.402，MySQL 8.4.9，Docker 29.9.3，Unity 2022.3.62f3c1。API 连接独立 MySQL 空库，使用合成学校和学生。

| 项目 | 实际结果 |
| --- | --- |
| .NET 构建与迁移 | 编译通过，零警告。隔离空库启动后健康检查通过，记录迁移 002 至 006。 |
| 发码与预览 | 旧码在补发后失效。漏写学号前导零时，预览与确认均返回统一错误，原码仍可用。正确预览仅返回学校和脱敏资料，未产生绑定。 |
| 名单归属与并发 | 跨校同号按凭证定位。两个学生同时使用同一凭证确认，仅一个成功。成功者可安全重试，同一账号尝试绑定第二条名单被拒绝。 |
| 登录限制 | 无凭证预览被拒绝。 |
| Unity 编译与 PlayMode | 隔离工程导入和编译通过。SampleScene 与 MobileScene 均连接隔离 API，验证错误学号拦截、正确绑定、返回首页及重新打开后查询绑定。日志标记为 `SCHOOL_IDENTITY_PLAYMODE_PASS`。 |
| B 机和 Android 真机 | 待验收。 |

接口复验脚本为 [test-school-identity.ps1](../../tools/test-school-identity.ps1)，结果为 `School identity checks passed.`。
