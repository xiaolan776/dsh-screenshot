/**
 * Screenshot bundle — Host half.
 *
 * A browser page cannot draw on the desktop, so the interactive part of the
 * capture lives here instead: one PowerShell helper process owns the frozen
 * frame, the full-screen native selector (overlay.cs, compiled once and cached
 * by content hash), and the Win32 calls that minimize and restore the Harness
 * window. The Client half asks for one capture over a loopback route and puts
 * the returned PNG into the composer, exactly like a pasted image.
 *
 * Protocol on the helper's stdin, one reply line per request:
 *   cap|<png path>                     freeze the virtual screen into a PNG
 *   hide                               minimize the Harness main window -> "OK <hwnd>"
 *   restore|<hwnd>                     bring that window back
 *   overlay|<frame>|<out>|<0|1>        show the selector -> "OK done|cancel|copied|saved"
 *   selftest|<frame>|<out>             composite a synthetic crop without a window
 */
import { spawn } from 'node:child_process'
import { randomUUID } from 'node:crypto'
import { readFile, unlink } from 'node:fs/promises'
import { tmpdir } from 'node:os'
import { dirname, join } from 'node:path'
import { fileURLToPath } from 'node:url'

/** Capture route the Client half reads; keep in sync with `client.js`. */
export const SHOT_ROUTE = '/dsh-screenshot/shot'

/** Marker header the Client half sends; see `refuse()` for what it stops. */
const SHOT_HEADER = 'x-dsh-screenshot'
const SHOT_HEADER_VALUE = 'capture'

/** A warm helper retires after this much disuse, so an idle tool holds no process. */
const IDLE_RETIRE_MS = 60_000
/** Start-up budget: PowerShell, WinForms, and the cached overlay assembly. */
const READY_TIMEOUT_MS = 30_000
/** Budget for one screen freeze. */
const CAPTURE_TIMEOUT_MS = 25_000
/** Budget for hiding or restoring the Harness window. */
const WINDOW_TIMEOUT_MS = 15_000
/** Budget for the whole interactive session; Node's own request limit is 300 s. */
const OVERLAY_TIMEOUT_MS = 240_000
/** Budget for the headless composite used to verify this build. */
const SELFTEST_TIMEOUT_MS = 90_000
/** Time for the compositor to hide or restore the Harness window before a frame is taken. */
const WINDOW_SETTLE_MS = 350

/** The native selector, compiled by the helper; resolves to this package's file. */
const OVERLAY_SOURCE = join(dirname(fileURLToPath(import.meta.url)), 'overlay.cs')

/**
 * Helper program. Joining an array keeps every PowerShell line literal in this
 * file, and no line may contain the `|` field separator used by the protocol.
 * The overlay assembly is compiled once into a temp DLL named by the SHA-1 of
 * its source, so plugin updates recompile and later launches only load it.
 */
const HELPER_SCRIPT = [
  "$ErrorActionPreference = 'Stop'",
  '[Console]::InputEncoding = [System.Text.Encoding]::UTF8',
  '[Console]::OutputEncoding = [System.Text.Encoding]::UTF8',
  'Add-Type -AssemblyName System.Drawing',
  'Add-Type -AssemblyName System.Windows.Forms',
  // Without this the process is DPI-virtualized: a 150% display would freeze a
  // scaled-down desktop and every coordinate would be off.
  'Add-Type -Namespace DshShotNative -Name Dpi -MemberDefinition ' +
    "'[System.Runtime.InteropServices.DllImport(\"user32.dll\")] public static extern bool SetProcessDPIAware();'",
  '[DshShotNative.Dpi]::SetProcessDPIAware() | Out-Null',
  '$script:DshOverlayReady = $false',
  '$overlaySource = $env:DSH_SCREENSHOT_OVERLAY_CS',
  'if ($overlaySource -and (Test-Path -LiteralPath $overlaySource)) {',
  '  try {',
  '    $source = [System.IO.File]::ReadAllText($overlaySource, [System.Text.Encoding]::UTF8)',
  '    $hash = (Get-FileHash -LiteralPath $overlaySource -Algorithm SHA1).Hash.Substring(0, 12)',
  '    $assembly = Join-Path ([System.IO.Path]::GetTempPath()) ("dsh-shot-overlay-" + $hash + ".dll")',
  '    if (-not (Test-Path -LiteralPath $assembly)) {',
  "      Add-Type -TypeDefinition $source -ReferencedAssemblies 'System.Windows.Forms','System.Drawing' -OutputAssembly $assembly",
  '    }',
  '    [void][System.Reflection.Assembly]::LoadFrom($assembly)',
  '    $script:DshOverlayReady = $true',
  '  } catch {',
  '    try {',
  "      Add-Type -TypeDefinition ([System.IO.File]::ReadAllText($overlaySource, [System.Text.Encoding]::UTF8)) -ReferencedAssemblies 'System.Windows.Forms','System.Drawing'",
  '      $script:DshOverlayReady = $true',
  '    } catch {',
  "      Write-Output ('ERR overlay assembly: ' + $_.Exception.Message)",
  '    }',
  '  }',
  '}',
  'function Invoke-DshCapture([string]$Target) {',
  '  $bounds = [System.Windows.Forms.SystemInformation]::VirtualScreen',
  '  $bitmap = New-Object System.Drawing.Bitmap($bounds.Width, $bounds.Height)',
  '  $graphics = [System.Drawing.Graphics]::FromImage($bitmap)',
  '  try {',
  '    $graphics.CopyFromScreen($bounds.Left, $bounds.Top, 0, 0, $bitmap.Size)',
  '    $bitmap.Save($Target, [System.Drawing.Imaging.ImageFormat]::Png)',
  '  } finally {',
  '    $graphics.Dispose()',
  '    $bitmap.Dispose()',
  '  }',
  '}',
  "Write-Output 'READY'",
  '[Console]::Out.Flush()',
  'while ($true) {',
  '  $line = [Console]::In.ReadLine()',
  '  if ($null -eq $line) { break }',
  '  $line = $line.Trim()',
  "  if ($line -eq '' -or $line -eq 'QUIT') { break }",
  "  $parts = $line.Split('|')",
  '  try {',
  '    switch ($parts[0]) {',
  "      'cap' { Invoke-DshCapture ([string]$parts[1]); Write-Output 'OK captured' }",
  "      'hide' { $handle = [DshShot.Win]::HideMainWindow(); Write-Output ('OK ' + $handle) }",
  "      'restore' { [DshShot.Win]::Restore([long]$parts[1]); Write-Output 'OK restored' }",
  "      'overlay' {",
  "        $outcome = [DshShot.Entry]::Run([string]$parts[1], [string]$parts[2], [bool]($parts[3] -eq '1'))",
  "        Write-Output ('OK ' + $outcome)",
  '      }',
  "      'selftest' {",
  '        $size = [DshShot.Entry]::SelfTest([string]$parts[1], [string]$parts[2])',
  "        Write-Output ('OK ' + $size)",
  '      }',
  "      default { Write-Output ('ERR unknown command ' + $parts[0]) }",
  '    }',
  '  } catch {',
  "    Write-Output ('ERR ' + $_.Exception.Message)",
  '  }',
  '  [Console]::Out.Flush()',
  '}',
].join('\n')

/** Base64 UTF-16LE for `powershell.exe -EncodedCommand`; quoting never reaches a shell. */
function encodePowerShell(script) {
  return Buffer.from(script, 'utf16le').toString('base64')
}

/** Settle with `promise`, or reject once `ms` elapse. */
function withTimeout(promise, ms, message) {
  return new Promise((resolve, reject) => {
    const timer = setTimeout(() => reject(new Error(message)), ms)
    if (typeof timer.unref === 'function') timer.unref()
    promise.then(
      (value) => { clearTimeout(timer); resolve(value) },
      (error) => { clearTimeout(timer); reject(error) },
    )
  })
}

/** One line of a child's stdout, first line of a failure message only. */
function firstLine(text) {
  return String(text ?? '').split(/\r?\n/u)[0].trim()
}

const delay = (ms) => new Promise((resolve) => { const timer = setTimeout(resolve, ms); if (typeof timer.unref === 'function') timer.unref() })

/** Temp path for one request's frame or crop. */
function tempPng(label) {
  return join(tmpdir(), `dsh-screenshot-${label}-${randomUUID()}.png`)
}

/**
 * One PowerShell process serving every native step of a capture.
 *
 * Requests are serialized by the route owner: the helper answers one line per
 * command, and the interactive overlay blocks its stdin loop for the whole
 * session. A crashed or silent helper is killed, and the next request starts a
 * new one.
 */
class ScreenHelper {
  constructor(logger) {
    this.logger = logger
    this.child = undefined
    this.starting = undefined
    this.readyWaiter = undefined
    this.lines = []
    this.waiter = undefined
    this.retireTimer = undefined
    this.disposed = false
  }

  /** Run one protocol line and return its `OK` payload. */
  async command(line, timeoutMs) {
    if (this.disposed) throw new Error('截图插件已停用')
    if (process.platform !== 'win32') throw new Error('当前系统不支持截图（仅 Windows 可用）')
    const child = await this.ensure()
    let answer
    try {
      child.stdin.write(`${line}\n`)
      answer = await withTimeout(this.readLine(), timeoutMs, `截图助手超时（${line.split('|')[0]}）`)
    } catch (error) {
      this.abort()
      throw error
    } finally {
      this.scheduleRetire()
    }
    if (answer.startsWith('ERR')) throw new Error(firstLine(answer.slice(3)) || '截图助手执行失败')
    return answer.startsWith('OK') ? answer.slice(2).trim() : answer
  }

  /** Kill the helper now; whatever window it owned comes back with it. */
  abort() {
    const child = this.child
    this.child = undefined
    this.starting = undefined
    this.lines.length = 0
    this.rejectWaiter(new Error('截图助手已停止'))
    if (this.readyWaiter !== undefined) {
      const waiter = this.readyWaiter
      this.readyWaiter = undefined
      waiter.reject(new Error('截图助手已停止'))
    }
    if (child === undefined) return
    child.kill()
  }

  /** Stop the helper and refuse later commands (plugin unload). */
  dispose() {
    this.disposed = true
    this.stop()
  }

  /** Ask the helper to leave, then make sure the process is gone. */
  stop() {
    if (this.retireTimer !== undefined) {
      clearTimeout(this.retireTimer)
      this.retireTimer = undefined
    }
    const child = this.child
    this.child = undefined
    this.starting = undefined
    this.lines.length = 0
    this.rejectWaiter(new Error('截图助手已停止'))
    if (child === undefined) return
    try { child.stdin.write('QUIT\n') } catch { /* the pipe may already be gone */ }
    const killTimer = setTimeout(() => { child.kill() }, 1_000)
    if (typeof killTimer.unref === 'function') killTimer.unref()
  }

  /** Drop a waiting reader so its caller fails instead of hanging. */
  rejectWaiter(error) {
    if (this.waiter === undefined) return
    const waiter = this.waiter
    this.waiter = undefined
    waiter.reject(error)
  }

  /** Next answer line. */
  readLine() {
    if (this.lines.length > 0) return Promise.resolve(this.lines.shift())
    return new Promise((resolve, reject) => {
      this.waiter = {
        resolve: (line) => { this.waiter = undefined; resolve(line) },
        reject: (error) => { this.waiter = undefined; reject(error) },
      }
    })
  }

  /** Start the helper once and wait for READY, dropping start-up noise. */
  ensure() {
    if (this.child !== undefined) return Promise.resolve(this.child)
    if (this.starting !== undefined) return this.starting
    const starting = this.spawnHelper()
    this.starting = starting
    return starting
  }

  /** Spawn PowerShell in an STA thread (the native selector needs one). */
  spawnHelper() {
    const child = spawn(
      'powershell.exe',
      [
        '-STA', '-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass',
        '-EncodedCommand', encodePowerShell(HELPER_SCRIPT),
      ],
      {
        windowsHide: true,
        stdio: ['pipe', 'pipe', 'pipe'],
        env: { ...process.env, DSH_SCREENSHOT_OVERLAY_CS: OVERLAY_SOURCE },
      },
    )
    this.child = child
    let buffered = ''
    const ready = new Promise((resolve, reject) => {
      this.readyWaiter = { resolve, reject }
    })
    child.stdout.setEncoding('utf8')
    child.stdout.on('data', (chunk) => {
      buffered += chunk
      let index = buffered.indexOf('\n')
      while (index !== -1) {
        const line = buffered.slice(0, index).trim()
        buffered = buffered.slice(index + 1)
        if (this.readyWaiter !== undefined) {
          // Anything before READY is start-up noise, not a protocol answer.
          if (line === 'READY') {
            const waiter = this.readyWaiter
            this.readyWaiter = undefined
            waiter.resolve()
          } else if (line !== '') {
            this.logger?.warn?.('dsh-screenshot: helper start-up:', line)
          }
        } else if (line !== '') {
          if (this.waiter !== undefined) this.waiter.resolve(line)
          else this.lines.push(line)
        }
        index = buffered.indexOf('\n')
      }
    })
    // The helper reports failures on stdout; stderr only carries host noise.
    child.stderr.on('data', () => { /* drain, so the pipe cannot fill */ })
    const closed = (error) => {
      if (this.child === child) {
        this.child = undefined
        this.starting = undefined
      }
      const failure = error instanceof Error ? error : new Error('截图助手已退出')
      if (this.readyWaiter !== undefined) {
        const waiter = this.readyWaiter
        this.readyWaiter = undefined
        waiter.reject(failure)
      }
      this.rejectWaiter(failure)
    }
    child.on('error', (error) => {
      this.logger?.warn?.('dsh-screenshot: capture helper failed to start:', error)
      closed(new Error(`无法启动截图助手：${firstLine(error.message)}`))
    })
    child.on('close', () => { closed(new Error('截图助手已退出')) })
    return withTimeout(ready, READY_TIMEOUT_MS, '启动截图助手超时').then(
      () => {
        this.starting = undefined
        this.scheduleRetire()
        return child
      },
      (error) => {
        this.starting = undefined
        this.stop()
        throw error
      },
    )
  }

  /** Retire the helper after a quiet minute; the next capture starts a new one. */
  scheduleRetire() {
    if (this.retireTimer !== undefined) clearTimeout(this.retireTimer)
    const timer = setTimeout(() => { this.stop() }, IDLE_RETIRE_MS)
    if (typeof timer.unref === 'function') timer.unref()
    this.retireTimer = timer
  }
}

/**
 * Restore a minimized Harness window from a one-shot PowerShell, for the case
 * where the helper died while it owned that window.
 * @param handle - window handle the helper reported.
 */
async function restoreWindowExternally(handle) {
  if (!handle) return
  const script = [
    "$ErrorActionPreference = 'Stop'",
    'Add-Type -Namespace DshShotNative -Name Window ' +
      "'[System.Runtime.InteropServices.DllImport(\"user32.dll\")] public static extern bool ShowWindow(System.IntPtr hWnd, int cmd); " +
      "[System.Runtime.InteropServices.DllImport(\"user32.dll\")] public static extern bool SetForegroundWindow(System.IntPtr hWnd);'",
    `[DshShotNative.Window]::ShowWindow([System.IntPtr]::new(${Number(handle)}), 9) | Out-Null`,
    `[DshShotNative.Window]::SetForegroundWindow([System.IntPtr]::new(${Number(handle)})) | Out-Null`,
  ].join('\n')
  await new Promise((resolve) => {
    const child = spawn('powershell.exe', ['-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-EncodedCommand', encodePowerShell(script)], {
      windowsHide: true,
      stdio: 'ignore',
    })
    child.on('error', () => { resolve() })
    child.on('close', () => { resolve() })
  })
}

/**
 * Freeze the screen, optionally hide the Harness window, and show the selector.
 * @param helper - the process serving every native step.
 * @param options - `{ mode, hide, english }`.
 * @returns `{ kind: 'image', bytes }` or `{ kind: 'cancel' | 'copied' | 'saved' }`.
 */
async function shoot(helper, options) {
  const frame = tempPng('frame')
  const crop = tempPng('crop')
  let handle = 0
  let restored = false
  const restoreWindow = async () => {
    if (!handle || restored) return
    restored = true
    try {
      await helper.command(`restore|${handle}`, WINDOW_TIMEOUT_MS)
    } catch (error) {
      // The helper kept the window minimized while it died: restore it alone.
      helper.abort()
      await restoreWindowExternally(handle)
      throw error
    }
  }
  try {
    if (options.hide) {
      handle = Number(await helper.command('hide', WINDOW_TIMEOUT_MS)) || 0
      if (handle) await delay(WINDOW_SETTLE_MS)
    }
    await helper.command(`cap|${frame}`, CAPTURE_TIMEOUT_MS)
    if (options.mode === 'dry') return { kind: 'image', bytes: await readFile(frame) }
    if (options.mode === 'selftest') {
      await helper.command(`selftest|${frame}|${crop}`, SELFTEST_TIMEOUT_MS)
      return { kind: 'image', bytes: await readFile(crop) }
    }
    const outcome = await helper.command(
      `overlay|${frame}|${crop}|${options.english ? 1 : 0}`,
      OVERLAY_TIMEOUT_MS,
    )
    if (outcome === 'done') return { kind: 'image', bytes: await readFile(crop) }
    if (outcome === 'cancel' || outcome === 'copied' || outcome === 'saved') return { kind: outcome }
    throw new Error(`截图助手返回了未知结果：${outcome}`)
  } finally {
    await restoreWindow().catch((error) => {
      helper.logger?.warn?.('dsh-screenshot: restoring the Harness window failed:', error)
    })
    void unlink(frame).catch(() => { /* never written */ })
    void unlink(crop).catch(() => { /* never written */ })
  }
}

/** Answer with JSON, for the refusals the Client half reports verbatim. */
function sendJson(res, status, payload) {
  const body = Buffer.from(JSON.stringify(payload), 'utf8')
  res.writeHead(status, {
    'content-type': 'application/json; charset=utf-8',
    'content-length': String(body.length),
    'cache-control': 'no-store',
  })
  res.end(body)
}

/** Loopback-only route: a frame never leaves this machine. */
function isLoopback(req) {
  const address = req?.socket?.remoteAddress ?? ''
  return address === '127.0.0.1' || address === '::1' || address === '::ffff:127.0.0.1'
}

/**
 * Answer one capture request.
 * @param helper - the native helper.
 * @param serial - serializer shared with every other capture.
 * @param req - HTTP request from the page.
 * @param res - response owned by this handler.
 */
async function respondShot(helper, serial, req, res) {
  if (req.method !== 'GET' && req.method !== 'HEAD') {
    sendJson(res, 405, { error: '截图接口只接受 GET' })
    return
  }
  if (!isLoopback(req)) {
    sendJson(res, 403, { error: '截图接口只在本机可用' })
    return
  }
  if (req.headers[SHOT_HEADER] !== SHOT_HEADER_VALUE) {
    sendJson(res, 403, { error: '缺少截图请求标记' })
    return
  }
  const url = new URL(req.url ?? '/', 'http://127.0.0.1')
  const options = {
    mode: url.searchParams.get('mode') === 'selftest' || url.searchParams.get('mode') === 'dry'
      ? url.searchParams.get('mode')
      : 'overlay',
    hide: url.searchParams.get('hide') !== '0',
    english: url.searchParams.get('english') === '1',
  }
  try {
    const result = await serial(() => shoot(helper, options))
    if (result.kind === 'image') {
      res.writeHead(200, {
        'content-type': 'image/png',
        'content-length': String(result.bytes.length),
        'cache-control': 'no-store',
        'x-dsh-screenshot-outcome': 'done',
      })
      res.end(result.bytes)
      return
    }
    res.writeHead(204, { 'cache-control': 'no-store', 'x-dsh-screenshot-outcome': result.kind })
    res.end()
  } catch (error) {
    sendJson(res, 500, { error: firstLine(error instanceof Error ? error.message : error) || '截图失败' })
  }
}

/** Host plugin entry: one route and one helper process, both owned by this fiber. */
export const inject = ['webServer']

/**
 * @param ctx - Host context mounted for this bundle row.
 */
export function apply(ctx) {
  const helper = new ScreenHelper(ctx.logger)
  let queue = Promise.resolve()
  /** Serialize whole captures: the helper answers one session at a time. */
  const serial = (task) => {
    const next = queue.then(task, task)
    queue = next.then(() => undefined, () => undefined)
    return next
  }
  ctx.effect(() => () => { helper.dispose() }, 'dsh-screenshot: capture helper')
  ctx.effect(
    () => ctx.webServer.register({
      kind: 'exact',
      path: SHOT_ROUTE,
      handler: (req, res) => { void respondShot(helper, serial, req, res) },
    }),
    'dsh-screenshot: capture route',
  )
}
