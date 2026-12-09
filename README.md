# Screenshot

Screenshot adds a `截图` row to the composer's **+** menu and captures the whole
desktop with a native, WeChat-style full-screen selector that lives **outside**
the Harness window.

- **Entry:** composer **+** menu → the last row of the 命令 group, under
  `下载日志 export`: `截图 screenshot 框选屏幕区域并加入输入框`. Typing `/截图`
  or `/screenshot` runs the same action. The Add group at the top of that menu
  is a fixed list in the shipped client package, so a plugin row can only join
  the 命令 group.
- **Flow:** click → the screen freezes full-screen → drag a rectangle → adjust
  it → annotate → `确定` adds the crop to the composer. The tool row follows
  the selection: it sits under its right edge and flips above when the screen
  ends.
- **Selecting:** the selection has WeChat's green edge and eight white handles
  (corners and edge midpoints) to resize it; dragging inside moves it, and the
  arrow keys nudge it by one pixel (Shift: ten). While you drag a new region a
  magnifier follows the cursor, and the live size shows above the selection.
- **Tools:** 矩形, 椭圆, 箭头, 画笔, 文字, 马赛克, 序号, four stroke colours
  (红 / 黄 / 绿 / 蓝), 撤销, 重做, 保存, 复制, 取消, 确定. Text is typed inline
  at the click point; 序号 stamps 1, 2, 3… in order; 马赛克 pixelates the
  dragged block.
- **Keys:** Enter 确定, Esc 取消, double-click inside the selection 确定,
  right click 取消, Ctrl+Z 撤销, Ctrl+Y 重做, Ctrl+C 复制, Ctrl+S 保存,
  arrow keys nudge the selection.
- **Hide this window:** 设置 → 通用 → 截图时隐藏本窗口 (on by default). While a
  capture runs, the Harness window is minimized so it never appears in the
  frozen frame — the behaviour of WeChat's own screenshot. The window always
  comes back when the selector closes.
- **How it works:** the Host keeps one Windows PowerShell helper process (STA).
  It minimizes and restores the Harness window through Win32, freezes the
  virtual desktop with `System.Drawing`, and runs `overlay.cs` — compiled once
  and cached in %TEMP% under a hash of its source — as the interactive
  selector. The crop travels back over a loopback-only route of the Harness web
  server and lands in the composer as an image attachment. Frames are deleted
  from %TEMP% as soon as the request ends.
- **Latency:** about 0.7 s from click to selector when the helper is warm; the
  first capture after a quiet minute pays the helper's start-up. The helper
  retires after 60 s of disuse and on plugin unload.
- **Limits:** screen capture needs Windows (other systems answer
  `当前系统不支持截图`). The selector covers the whole virtual desktop, so every
  monitor is included, and it draws itself at the display's DPI so it keeps its
  size on a 150% or 200% screen. It is a native window: its own white tool row
  rather than the Harness theme, and 保存 opens the native file dialog.
  Copying uses the OS clipboard, so it does not depend on browser clipboard
  permissions. Runtime copy exists in Chinese and English; other interface
  languages fall back to English.

Turning the plugin off removes the menu row, the settings switch, and the
helper.

## License

MIT — see [LICENSE](LICENSE). The icon in `icon.svg` and the detail preview in
`docs/preview.svg` are part of this project and carry the same license.
