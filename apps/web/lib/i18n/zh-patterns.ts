// Regex-based translations for UI strings that contain runtime values.
// Patterns are matched against whitespace-normalized English text.
// Capture groups can be referenced in the replacement with $1, $2, etc.

export const ZH_PATTERN_RULES: ReadonlyArray<readonly [RegExp, string]> = [
  [/^of (\d+)$/, "/ 共 $1 个"],
  [/^Exporting (.+)…$/, "正在导出 $1…"],
  [/^Layers \((\d+)\)$/, "图层（$1）"],
  [/^Frames: (\d+)$/, "帧数：$1"],
  [/^Duration \(s\): (.+)$/, "时长（秒）：$1"],
  [/^Are you sure you want to unlink your (.+) account\?$/, "你确定要取消关联你的 $1 账户吗？"],
  [/^Failed to open wallpaper in editor: (.*)$/, "在编辑器中打开壁纸失败：$1"],
  [/^Idle - Last saved (.+)$/, "空闲 - 上次保存于 $1"],
  [/^Saving… - Last saved (.+)$/, "保存中… - 上次保存于 $1"],
  [/^Saving\.\.\. - Last saved (.+)$/, "保存中… - 上次保存于 $1"],
  [/^Saved - Last saved (.+)$/, "已保存 - 上次保存于 $1"],
  [/^Basic Layer (\d+)$/, "基础图层 $1"],
  [/^Text Layer (\d+)$/, "文本图层 $1"],
  [/^Gradient Layer (\d+)$/, "渐变图层 $1"],
  [/^Emitter Layer (\d+)$/, "发射器图层 $1"],
  [/^Emitter (\d+)$/, "发射器 $1"],
  [/^Replicator Layer (\d+)$/, "复制器图层 $1"],
  [/^Replicator (\d+)$/, "复制器 $1"],
  [/^Image Layer (\d+)$/, "图像图层 $1"],
  [/^Video Layer (\d+)$/, "视频图层 $1"],
  [/^Transform Layer (\d+)$/, "变换图层 $1"],
  [/^Liquid Glass Layer (\d+)$/, "液态玻璃图层 $1"],
];
