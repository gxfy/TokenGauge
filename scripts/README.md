# 工程脚本

`common.ps1` 查找 SDK 和仓库根。`run.ps1 [-Demo]` 启动程序，`build.ps1` 编译解决方案，`test.ps1 [-Windows]` 运行核心及可选 Windows 测试。

`publish.ps1` 生成 `artifacts/TokenGauge/` 下的自包含便携目录。`package-release.ps1` 默认在 `artifacts/release/` 生成安装包、便携 ZIP、校验单和更新清单。命令和清理范围见 [开发说明](../setup.md#命令)。
