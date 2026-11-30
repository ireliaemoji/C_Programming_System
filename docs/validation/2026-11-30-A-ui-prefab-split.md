# A 机平台 UI 预制体拆分验证

- 2026-11-30，Windows 10，Unity 2022.3.62f3c1。
- 基线 98b9984a849de62cd0f705886f02956a95617bee，加本轮未提交的 UI、场景和构建菜单，以及验收前的客户端修改。
- Unity 构建与 PlayMode 使用隔离工程。真实 API 只用于 Windows 播放器的健康探测。

| 项目 | 结果 |
| --- | --- |
| 场景与 Prefab 依赖 | 两端各 10 个页面及两个确认框为独立嵌套实例，序列化引用检查通过。场景依赖均只包含目标 UI 和背景。 |
| PC 与手机场景 PlayMode | 两端均通过发布预览、提示音开关、题号与复查恢复、断网交卷重试冒烟检查。 |
| Windows 构建 | 构建成功。BuildReport.packedAssets 核对未发现手机根、页面或专属背景。无图形模式启动并收到 API 健康响应。 |
| Android 构建 | 两次均进入 Gradle，下载 Google Maven 和 Gradle 插件依赖时 TLS 握手失败。APK 及其资源清单待验证。 |
| 现场验收 | 手机真机与 B 机待验收。 |
