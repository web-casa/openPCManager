# 第三方组件

| 组件 | 版本 | 许可证 | 用途 |
|---|---|---|---|
| [WPF-UI](https://github.com/lepoco/wpfui) | 4.3.0 | MIT | 随应用分发 |
| [Fluent UI System Icons](https://github.com/microsoft/fluentui-system-icons)（图标字体，由 WPF-UI 打包） | 随 WPF-UI 4.3.0 | MIT | 随应用分发 |
| [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet) | 8.4.2 | MIT | 随应用分发 |
| [System.Management](https://github.com/dotnet/runtime) | 11.0.1 | MIT | 读取 Defender 状态（WMI），随应用分发 |
| [.NET 运行时](https://github.com/dotnet/runtime) 与 [WPF](https://github.com/dotnet/wpf) | 11.0 | MIT | 自带运行时版本分发 |
| [xunit.v3](https://github.com/xunit/xunit) | 4.0.4 | Apache-2.0 | 仅测试 |

目前没有移植任何第三方项目的源码。正式发布前需要在发布包中附上各许可证全文。

## 图片素材

`Assets/Sky`、`Assets/Steps` 和 `Assets/Icons` 由 gpt-image-2.5 为本项目生成，提示词见 `design/art/prompts.json`；`AppIcon.ico` 由 `tools/make-icon.ps1` 绘制。没有使用第三方图片。AI 生成内容的版权保护在各国规定不同，公开发布前再确认一次。
