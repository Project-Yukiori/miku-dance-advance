# Powered by Yukiori

这是 MDA 启动画面使用的组合标识。两款 PNG 均为透明背景，文件名按放置标识的背景色区分。

| 使用场景 | 下载原图 |
| --- | --- |
| 浅色背景，深色字标 | [powered-by-yukiori-light.png](./powered-by-yukiori-light.png) |
| 深色背景，白色字标 | [powered-by-yukiori-dark.png](./powered-by-yukiori-dark.png) |

原图为 420 × 60 像素。按 MDA 的大小显示时，设为 140 × 20 逻辑像素即可。请保留图案与文字的组合，等比缩放。若背景明暗固定，直接选择对应的文件。

## 跟随网页主题

将两张图放在页面旁的 `branding` 目录中。下面的示例适用于背景随系统主题切换的页面。

```html
<picture>
  <source media="(prefers-color-scheme: dark)" srcset="branding/powered-by-yukiori-dark.png">
  <img src="branding/powered-by-yukiori-light.png" width="140" height="20" alt="Powered by Yukiori">
</picture>
```

## 使用说明

**展示完全自愿。** 如果你的应用或游戏使用了 Yukiori，可以原样复制、随产品分发和展示这两款标识，用于说明所用技术。这适用于开源、闭源、免费及商业项目。你也可以只写文字，或完全不展示。

不展示不影响适用许可证授予的权利。展示标识不能替代应保留的版权声明、源码获取说明或第三方通知。品牌及商标权仍归权利人所有，请勿借此暗示官方认证或背书。
