/**
 * Screenshot bundle — Client half.
 *
 * The capture itself is native: the Host freezes the desktop, shows a
 * full-screen WeChat-style selector outside this window, and returns the
 * annotated crop. This half therefore only owns the entry points — the row in
 * the composer's + menu, the General Settings switch that decides whether the
 * Harness window is minimized while capturing, and the composer insertion.
 *
 * Contributions:
 *   commandUi `screenshot`            the 截图 / Screenshot menu action.
 *   shell.overlay `dsh-screenshot`    the transparent guard shown while the
 *                                     native selector starts up.
 *   settings.general.item             the hide-window switch.
 */
window.__ModuleLoader__.load({
  id: '@local/dsh-screenshot',
  factory(require) {
    const React = require('react');
    const h = React.createElement;
    const { useEffect, useSyncExternalStore } = React;

    /** Dictionary namespace owned by this bundle. */
    const NS = 'dsh-screenshot';
    /** Host route answering one capture; keep in sync with `index.js`. */
    const SHOT_ROUTE = '/dsh-screenshot/shot';
    /** Marker header the Host requires; see `index.js` for why it exists. */
    const SHOT_HEADER = 'X-DSH-Screenshot';
    const SHOT_HEADER_VALUE = 'capture';
    /** Preference key for "minimize the Harness window while capturing". */
    const HIDE_KEY = 'dsh-screenshot.hide-window';

    const DICT = {
      zh: {
        'command.label': '截图',
        'command.description': '框选屏幕区域并放入输入框',
        'capturing': '正在截图…',
        'settings.title': '截图时隐藏本窗口',
        'settings.description': '开启后，截图期间会最小化 Harness 窗口，画面里不会出现本窗口（与微信截图一致）。',
        'notice.captureFailed': '截图失败：{message}',
        'notice.insertFailed': '截图未能放入输入框，请重试一次',
      },
      en: {
        'command.label': 'Screenshot',
        'command.description': 'Select a screen region and drop it into the composer',
        'capturing': 'Taking the screenshot…',
        'settings.title': 'Hide this window while capturing',
        'settings.description': 'When on, the Harness window is minimized during a capture, so it never appears in the shot (the WeChat behaviour).',
        'notice.captureFailed': 'Screenshot failed: {message}',
        'notice.insertFailed': 'The screenshot could not be added to the composer; try again',
      },
    };

    /** Menu-row glyph: a viewfinder with the region it frames. */
    function ScreenshotGlyph(props) {
      const size = (props && props.size) || 14;
      return h('svg', {
        viewBox: '0 0 24 24', width: size, height: size, fill: 'none', 'aria-hidden': true, style: { display: 'block' },
      },
        h('path', {
          d: 'M4 9V6.5A2.5 2.5 0 0 1 6.5 4H9M15 4h2.5A2.5 2.5 0 0 1 20 6.5V9M20 15v2.5a2.5 2.5 0 0 1-2.5 2.5H15M9 20H6.5A2.5 2.5 0 0 1 4 17.5V15',
          stroke: 'currentColor', strokeWidth: 1.6, strokeLinecap: 'round', strokeLinejoin: 'round',
        }),
        h('circle', { cx: 12, cy: 12, r: 2.2, fill: 'currentColor' }),
      );
    }

    /** Readable text for anything thrown or rejected. */
    function messageOf(error) {
      if (error instanceof Error && error.message) return error.message;
      const text = String(error === undefined ? '' : error);
      return text === '' ? 'unknown error' : text;
    }

    /** File-friendly timestamp for the attached image name. */
    function stampName() {
      const now = new Date();
      const pad = (value) => String(value).padStart(2, '0');
      return `${now.getFullYear()}${pad(now.getMonth() + 1)}${pad(now.getDate())}-${pad(now.getHours())}${pad(now.getMinutes())}${pad(now.getSeconds())}`;
    }

    /** Read the Host's refusal body, falling back to the status line. */
    async function readFailure(response) {
      try {
        const text = await response.text();
        if (text !== '') {
          try {
            const payload = JSON.parse(text);
            if (payload && typeof payload.error === 'string' && payload.error !== '') return payload.error;
          } catch {
            return text.slice(0, 200);
          }
        }
      } catch {
        // Fall through to the status line.
      }
      return `HTTP ${response.status}`;
    }

    /** Per-page preference: minimize the Harness window while capturing. */
    function createHidePreference() {
      const listeners = new Set();
      const stored = () => {
        try {
          const raw = localStorage.getItem(HIDE_KEY);
          return raw === null ? true : raw === '1';
        } catch {
          return true;
        }
      };
      let value = stored();
      const announce = () => { for (const listener of [...listeners]) listener(); };
      return {
        getSnapshot: () => value,
        subscribe: (listener) => {
          listeners.add(listener);
          return () => { listeners.delete(listener); };
        },
        /** Persist one choice and refresh every subscriber. */
        set(next) {
          value = next;
          try { localStorage.setItem(HIDE_KEY, next ? '1' : '0'); } catch { /* private mode */ }
          announce();
        },
        /** Re-read the stored value, for another tab having changed it. */
        refresh() {
          const next = stored();
          if (next === value) return;
          value = next;
          announce();
        },
      };
    }

    /** Put one PNG file into the composer through its own draft-attachment path. */
    function dispatchPaste(file) {
      try {
        const data = new DataTransfer();
        data.items.add(file);
        const event = new ClipboardEvent('paste', {
          clipboardData: data, bubbles: true, cancelable: true, composed: true,
        });
        return document.dispatchEvent(event) === false && event.defaultPrevented;
      } catch (error) {
        console.warn('[dsh-screenshot] synthetic paste unavailable:', error);
        return false;
      }
    }

    /**
     * One capture at a time: capture, receive the annotated crop, insert it.
     * @param ctx - the plugin's client context.
     * @param t - namespace translator.
     * @param preference - the hide-window switch.
     */
    function createController(ctx, t, preference) {
      const listeners = new Set();
      let snapshot = Object.freeze({ capturing: false, sessionId: null });

      const publish = (patch) => {
        snapshot = Object.freeze({ ...snapshot, ...patch });
        for (const listener of [...listeners]) listener();
      };
      const subscribe = (listener) => {
        listeners.add(listener);
        return () => { listeners.delete(listener); };
      };
      const getSnapshot = () => snapshot;

      /** Retained Session scope for one id, or undefined when it is gone. */
      const scopeOf = (sessionId) => {
        if (sessionId === null || sessionId === undefined) return undefined;
        try {
          return ctx.sessions === undefined ? undefined : ctx.sessions.scope(sessionId);
        } catch {
          return undefined;
        }
      };

      /** Conversation service and the addressed Session's input facade. */
      const composerOf = (actx) => {
        try {
          const scoped = actx !== undefined && typeof actx.get === 'function' ? actx.get('conversation') : undefined;
          const owner = scoped !== undefined ? scoped : ctx.get('conversation');
          if (owner === undefined) return {};
          return {
            conversation: owner,
            input: actx === undefined || typeof owner.input.for !== 'function' ? undefined : owner.input.for(actx),
          };
        } catch (error) {
          console.warn('[dsh-screenshot] composer unavailable:', error);
          return {};
        }
      };

      /** Surface one notice on the addressed Session's composer. */
      const notify = (sessionId, level, text) => {
        try {
          const { input } = composerOf(scopeOf(sessionId));
          if (input !== undefined && typeof input.notify === 'function') input.notify(level, text);
        } catch (error) {
          console.warn('[dsh-screenshot] notice failed:', error);
        }
      };

      /** Add one annotated crop to the Session's composer draft. */
      const insertImage = (sessionId, blob) => {
        const actx = scopeOf(sessionId);
        if (actx === undefined) return false;
        const { conversation, input } = composerOf(actx);
        if (conversation === undefined || input === undefined) return false;
        const file = new File([blob], `screenshot-${stampName()}.png`, { type: 'image/png' });
        if (typeof conversation.createDrafts === 'function' && typeof input.addAttachments === 'function') {
          let drafts = [];
          try {
            // A subagent continuation carries images inline instead of uploading them.
            const binding = ctx.sessions.binding(sessionId);
            const ordinary = binding !== undefined && binding.session.getSnapshot().subagent === null;
            drafts = conversation.createDrafts(sessionId, [file], ordinary);
            if (input.addAttachments(drafts.map((draft) => draft.id))) return true;
          } catch (error) {
            console.warn('[dsh-screenshot] the composer draft registry refused the image:', error);
          }
          if (drafts.length > 0 && typeof conversation.releaseDraftAttachments === 'function') {
            try { conversation.releaseDraftAttachments(drafts); } catch { /* nothing left to release */ }
          }
        }
        // Fallback: the composer's own document-level paste intake.
        const before = input.state === undefined ? 0 : input.state.getSnapshot().attachmentIds.length;
        if (!dispatchPaste(file)) return false;
        try {
          return input.state.getSnapshot().attachmentIds.length > before;
        } catch {
          return true;
        }
      };

      /** Return the keyboard to the composer once the native selector is gone. */
      const focusComposer = (sessionId) => {
        try {
          const { input } = composerOf(scopeOf(sessionId));
          if (input !== undefined && typeof input.focus === 'function') input.focus();
        } catch {
          // The Session was closed underneath the capture; nothing holds focus.
        }
      };

      /** Ask the Host for one capture and put its result into the composer. */
      const start = async (sessionId) => {
        if (sessionId === null || sessionId === undefined) return;
        if (snapshot.capturing) return;
        preference.refresh();
        const hide = preference.getSnapshot();
        let english = false;
        try {
          const active = ctx.locale.getLocale().active;
          english = active !== 'zh';
        } catch {
          // A missing locale service keeps the Chinese overlay copy.
        }
        publish({ capturing: true, sessionId });
        try {
          const response = await fetch(
            `${SHOT_ROUTE}?hide=${hide ? 1 : 0}&english=${english ? 1 : 0}&t=${Date.now()}`,
            { cache: 'no-store', headers: { [SHOT_HEADER]: SHOT_HEADER_VALUE } },
          );
          // 204 = the user cancelled, or the native selector copied/saved the image itself.
          if (response.status === 204) return;
          if (!response.ok) throw new Error(await readFailure(response));
          const blob = await response.blob();
          if (!insertImage(sessionId, blob)) notify(sessionId, 'error', t('notice.insertFailed'));
        } catch (error) {
          console.warn('[dsh-screenshot] capture failed:', error);
          notify(sessionId, 'error', t('notice.captureFailed', { message: messageOf(error) }));
        } finally {
          publish({ capturing: false });
          focusComposer(sessionId);
        }
      };

      return { subscribe, getSnapshot, start };
    }

    /**
     * Transparent guard while the Host freezes the screen and raises the native
     * selector: it swallows the keys that could otherwise reach a hidden
     * composer draft, and cannot appear in the frame because it paints nothing.
     */
    function CapturingLayer(props) {
      const state = useSyncExternalStore(props.controller.subscribe, props.controller.getSnapshot, props.controller.getSnapshot);
      useEffect(() => {
        if (!state.capturing) return undefined;
        const onKeyDown = (event) => {
          if (event.key !== 'Enter' && event.key !== 'Escape') return;
          event.preventDefault();
          event.stopPropagation();
        };
        window.addEventListener('keydown', onKeyDown, true);
        return () => { window.removeEventListener('keydown', onKeyDown, true); };
      }, [state.capturing]);
      if (!state.capturing) return null;
      return h('div', {
        role: 'presentation',
        'aria-busy': true,
        style: {
          position: 'fixed', inset: 0, zIndex: 60, background: 'transparent',
          cursor: 'progress', touchAction: 'none',
        },
      });
    }

    /** General Settings switch: minimize the Harness window while capturing. */
    function HideWindowRow(props) {
      const { t, preference } = props;
      const enabled = useSyncExternalStore(preference.subscribe, preference.getSnapshot, preference.getSnapshot);
      return h('div', {
        style: {
          display: 'flex', alignItems: 'center', gap: 8, padding: '16px 0',
          borderBottom: '0.5px solid var(--dsw-alias-border-l2)',
        },
      },
        h('div', {
          style: { flex: 1, minWidth: 0, display: 'flex', flexDirection: 'column', gap: 4, paddingRight: 48 },
        },
          h('div', {
            style: { fontSize: 14, fontWeight: 400, lineHeight: '22px', color: 'var(--dsw-alias-label-primary)' },
          }, t('settings.title')),
          h('div', {
            style: { fontSize: 12, fontWeight: 400, lineHeight: '18px', color: 'var(--dsw-alias-label-tertiary)' },
          }, t('settings.description')),
        ),
        h('button', {
          type: 'button',
          role: 'switch',
          'aria-checked': enabled,
          'aria-label': t('settings.title'),
          onClick: () => { preference.set(!enabled); },
          style: {
            flex: 'none', position: 'relative', width: 40, height: 24, padding: 0,
            border: 'none', borderRadius: 12, cursor: 'pointer',
            background: enabled ? 'var(--dsw-alias-brand-primary)' : 'var(--dsw-alias-border-l2)',
            transition: 'background 120ms ease',
          },
        },
          h('span', {
            style: {
              position: 'absolute', top: 3, left: enabled ? 19 : 3, width: 18, height: 18,
              borderRadius: '50%', background: '#fff', boxShadow: '0 1px 2px rgba(0, 0, 0, 0.25)',
              transition: 'left 120ms ease',
            },
          }),
        ),
      );
    }

    return {
      inject: ['slots', 'locale', 'sessions'],
      /**
       * @param ctx - the client context this bundle's row owns.
       */
      apply(ctx) {
        const t = ctx.locale.bind(NS);
        const preference = createHidePreference();
        const controller = createController(ctx, t, preference);
        ctx.effect(() => ctx.locale.register(NS, DICT), 'dsh-screenshot: dictionaries');

        // An action-kind contribution: picking it consumes the trigger token and
        // runs here, submitting nothing.
        ctx.inject(['commandUi'], (scope) => {
          const commands = scope.get('commandUi');
          if (commands === undefined) return;
          scope.effect(() => commands.register({
            name: 'screenshot',
            label: () => t('command.label'),
            description: () => t('command.description'),
            icon: ScreenshotGlyph,
            available: () => true,
            ui: {
              kind: 'action',
              run: (session) => { void controller.start(session === undefined ? null : session.sessionId); },
            },
          }), 'dsh-screenshot: composer command');
        });

        ctx.slots.inject('shell.overlay', () => ctx.slots.register({
          name: 'shell.overlay',
          id: 'dsh-screenshot',
          order: 40,
        }, () => h(CapturingLayer, { controller })));

        ctx.slots.inject('settings.general.item', () => ctx.slots.register({
          name: 'settings.general.item',
          id: 'screenshot-hide-window',
          order: 30,
          locale: NS,
        }, () => h(HideWindowRow, { t, preference })));
      },
    };
  },
});
