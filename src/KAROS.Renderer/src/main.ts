import { ClockWidget } from './clock/clock';
import { CalendarWidget } from './calendar/calendar';
import { TodoWidget } from './todo/todo';
import type { HostEnvelope, RendererStateDto } from './types';

function postToHost(action: string, payload: Record<string, unknown> = {}): void {
  window.chrome?.webview?.postMessage(JSON.stringify({ action, payload }));
}

function mustEl<T extends HTMLElement = HTMLElement>(id: string): T {
  const el = document.getElementById(id) as T | null;
  if (!el) throw new Error(`Missing required DOM element #${id}`);
  return el;
}

const clock = new ClockWidget(mustEl('clock-display'));

const calendar = new CalendarWidget(
  mustEl('cal-month-title'),
  mustEl('cal-weekdays'),
  mustEl('cal-days'),
  mustEl('cal-prev'),
  mustEl('cal-next')
);

const todo = new TodoWidget(
  mustEl('todo-list'),
  mustEl('todo-inline-host'),
  mustEl('todo-add-btn'),
  {
    onRequestAdd(rect) {
      const dpr = window.devicePixelRatio || 1;
      postToHost('requestInlineAdd', {
        x: Math.round(rect.left * dpr),
        y: Math.round(rect.top * dpr),
        width: Math.round(rect.width * dpr),
        height: Math.round(28 * dpr),
      });
    },
    onRequestEdit(id, currentText, rect) {
      const dpr = window.devicePixelRatio || 1;
      postToHost('requestInlineEdit', {
        id,
        text: currentText,
        x: Math.round(rect.left * dpr),
        y: Math.round(rect.top * dpr),
        width: Math.round(rect.width * dpr),
        height: Math.round(Math.max(26, rect.height) * dpr),
      });
    },
    onComplete(id) {
      postToHost('todoComplete', { id });
    },
    onDelete(id) {
      postToHost('todoDelete', { id });
    },
  }
);

let systemSuspended = false;
let clockVisible = true;
let calendarVisible = true;

function reportInteractiveBounds(): void {
  const dpr = window.devicePixelRatio || 1;
  const calEl = mustEl('calendar-widget');
  const todoEl = mustEl('todo-widget');
  const calRect = calEl.getBoundingClientRect();
  const todoRect = todoEl.getBoundingClientRect();

  // Clock widget stays click-through; visible Calendar & To-do panels are interactive.
  const rects = [calRect, todoRect]
    .filter((r) => r.width > 0 && r.height > 0)
    .map((r) => ({
      x: Math.round(r.left * dpr),
      y: Math.round(r.top * dpr),
      width: Math.round(r.width * dpr),
      height: Math.round(r.height * dpr),
    }));

  postToHost('widgetBoundsUpdate', { interactiveRects: rects });
}

function setStageBlur(active: boolean): void {
  mustEl('wallpaper-stage').classList.toggle('blurred', Boolean(active));
}

function applyWidgetVisibility(state: RendererStateDto): void {
  const showMaster = state.widgets.showWidgets ?? true;
  const showClock = showMaster && (state.widgets.showClock ?? true);
  const showCalendar = showMaster && (state.widgets.showCalendar ?? true);
  const showTodo = showMaster && (state.widgets.showTodo ?? true);
  const hasTopRow = showClock || showCalendar;
  const anyVisible = hasTopRow || showTodo;

  clockVisible = showClock;
  calendarVisible = showCalendar;

  const gridEl = mustEl('widget-grid');
  const clockEl = mustEl('clock-widget');
  const calEl = mustEl('calendar-widget');
  const todoEl = mustEl('todo-widget');

  gridEl.style.display = anyVisible ? 'grid' : 'none';
  clockEl.style.display = showClock ? 'flex' : 'none';
  calEl.style.display = showCalendar ? 'flex' : 'none';
  todoEl.style.display = showTodo ? 'flex' : 'none';

  if (showTodo && hasTopRow) {
    gridEl.style.gridTemplateColumns = 'var(--top-cell-width) var(--top-cell-width)';
    gridEl.style.gridTemplateRows = 'var(--top-row-height) var(--todo-height)';
    todoEl.style.gridColumn = '1 / span 2';
  } else if (showTodo) {
    gridEl.style.gridTemplateColumns = 'calc(var(--top-cell-width) * 2 + var(--panel-gap))';
    gridEl.style.gridTemplateRows = 'var(--todo-height)';
    todoEl.style.gridColumn = '1';
  } else if (showClock && showCalendar) {
    gridEl.style.gridTemplateColumns = 'var(--top-cell-width) var(--top-cell-width)';
    gridEl.style.gridTemplateRows = 'var(--top-row-height)';
  } else if (hasTopRow) {
    gridEl.style.gridTemplateColumns = 'var(--top-cell-width)';
    gridEl.style.gridTemplateRows = 'var(--top-row-height)';
  }
}

function syncWidgetTimers(): void {
  clock.setSuspended(systemSuspended || !clockVisible);
  calendar.setSuspended(systemSuspended || !calendarVisible);
}

function applyState(state: RendererStateDto): void {
  const root = document.documentElement.style;
  root.setProperty('--desktop-bg', state.appearance.desktopBackground);
  root.setProperty('--desktop-fg', state.appearance.desktopForeground);
  root.setProperty('--panel-bg', state.appearance.panelBackground);
  root.setProperty('--panel-fg', state.appearance.panelForeground);
  root.setProperty('--border-color', state.appearance.borderColor);
  root.setProperty('--accent-color', state.appearance.accentColor);

  const vw = window.innerWidth || 1920;
  const vh = window.innerHeight || 1080;
  const maxGridWidth = Math.max(360, Math.floor(vw * 0.48) - state.widgets.insetLeft);
  const cellWidth = Math.min(state.widgets.topCellWidth, Math.floor((maxGridWidth - state.widgets.gap) / 2));
  const maxGridHeight = Math.max(320, Math.floor(vh * 0.62) - state.widgets.insetTop);
  const totalConfiguredH = state.widgets.topRowHeight + state.widgets.todoHeight + state.widgets.gap;
  const scaleH = totalConfiguredH > maxGridHeight ? maxGridHeight / totalConfiguredH : 1;

  root.setProperty('--inset-left', `${state.widgets.insetLeft}px`);
  root.setProperty('--inset-top', `${state.widgets.insetTop}px`);
  root.setProperty('--panel-gap', `${state.widgets.gap}px`);
  root.setProperty('--top-cell-width', `${cellWidth}px`);
  root.setProperty('--top-row-height', `${Math.round(state.widgets.topRowHeight * scaleH)}px`);
  root.setProperty('--todo-height', `${Math.round(state.widgets.todoHeight * scaleH)}px`);

  if (typeof state.blurActive === 'boolean') {
    setStageBlur(state.blurActive);
  }

  const imgEl = mustEl('wallpaper-image');
  if (state.appearance.backgroundMode === 'image' && state.appearance.backgroundImageUrl) {
    imgEl.style.display = 'block';
    imgEl.style.backgroundImage = `url("${state.appearance.backgroundImageUrl}")`;
    imgEl.style.backgroundPosition = 'center center';
    switch (state.appearance.imageFit) {
      case 'contain':
        imgEl.style.backgroundSize = 'contain';
        imgEl.style.backgroundRepeat = 'no-repeat';
        break;
      case 'stretch':
        imgEl.style.backgroundSize = '100% 100%';
        imgEl.style.backgroundRepeat = 'no-repeat';
        break;
      case 'center':
        imgEl.style.backgroundSize = 'auto';
        imgEl.style.backgroundRepeat = 'no-repeat';
        break;
      case 'tile':
        imgEl.style.backgroundSize = 'auto';
        imgEl.style.backgroundRepeat = 'repeat';
        break;
      case 'cover':
      default:
        imgEl.style.backgroundSize = 'cover';
        imgEl.style.backgroundRepeat = 'no-repeat';
        break;
    }
  } else {
    imgEl.style.display = 'none';
    imgEl.style.backgroundImage = 'none';
  }

  applyWidgetVisibility(state);
  clock.configure(state.widgets.use24HourClock);
  calendar.configure(state.widgets.firstDayOfWeek);
  todo.setTasks(state.tasks);
  syncWidgetTimers();

  reportInteractiveBounds();
  window.requestAnimationFrame(() => reportInteractiveBounds());
}

function handleForwardedPointer(payload: { kind: string; x: number; y: number; delta?: number }): void {
  const dpr = window.devicePixelRatio || 1;
  const cssX = payload.x / dpr;
  const cssY = payload.y / dpr;
  const target = document.elementFromPoint(cssX, cssY) as HTMLElement | null;
  if (!target) return;

  if (payload.kind === 'click') {
    const clickable = target.closest('button, .cal-month-title') as HTMLElement | null;
    clickable?.click();
  } else if (payload.kind === 'wheel') {
    const todoList = target.closest('#todo-list');
    if (todoList) {
      todo.scrollBy(-(payload.delta ?? 0) * 0.45);
    }
  }
}

window.chrome?.webview?.addEventListener('message', (event) => {
  const msg = event.data as HostEnvelope;
  if (!msg || !msg.type) return;

  switch (msg.type) {
    case 'syncState':
      applyState(msg.payload as RendererStateDto);
      break;
    case 'setBlur': {
      const { active } = msg.payload as { active: boolean };
      setStageBlur(Boolean(active));
      break;
    }
    case 'setSuspended': {
      const { suspended } = msg.payload as { suspended: boolean };
      systemSuspended = Boolean(suspended);
      syncWidgetTimers();
      break;
    }
    case 'pointerInput':
      handleForwardedPointer(msg.payload as { kind: string; x: number; y: number; delta?: number });
      break;
  }
});

window.addEventListener('resize', () => reportInteractiveBounds());
postToHost('rendererReady');
