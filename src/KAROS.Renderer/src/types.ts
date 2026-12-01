export interface TodoItemDto {
  id: number;
  text: string;
  createdAtUtc: string;
}

export interface RendererStateDto {
  appearance: {
    desktopBackground: string;
    desktopForeground: string;
    panelBackground: string;
    panelForeground: string;
    borderColor: string;
    accentColor: string;
    backgroundMode: 'solid' | 'image';
    backgroundImageUrl: string;
    imageFit: 'cover' | 'contain' | 'stretch' | 'center' | 'tile';
  };
  widgets: {
    showWidgets: boolean;
    showClock: boolean;
    showCalendar: boolean;
    showTodo: boolean;
    insetLeft: number;
    insetTop: number;
    gap: number;
    topCellWidth: number;
    topRowHeight: number;
    todoHeight: number;
    use24HourClock: boolean;
    firstDayOfWeek: number;
  };
  tasks: TodoItemDto[];
  blurActive?: boolean;
}

export interface HostEnvelope {
  type: 'syncState' | 'setBlur' | 'setSuspended' | 'pointerInput';
  payload: unknown;
}

export interface ChromeWebViewBridge {
  postMessage(message: string): void;
  addEventListener(type: 'message', listener: (ev: { data: HostEnvelope }) => void): void;
}

declare global {
  interface Window {
    chrome?: {
      webview?: ChromeWebViewBridge;
    };
  }
}
