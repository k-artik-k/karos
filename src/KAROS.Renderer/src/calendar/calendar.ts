const MONTH_NAMES = [
  'January', 'February', 'March', 'April', 'May', 'June',
  'July', 'August', 'September', 'October', 'November', 'December'
];

const WEEKDAY_NAMES = ['Su', 'Mo', 'Tu', 'We', 'Th', 'Fr', 'Sa'];

export class CalendarWidget {
  private readonly titleEl: HTMLElement;
  private readonly weekdaysEl: HTMLElement;
  private readonly daysEl: HTMLElement;
  private firstDayOfWeek = 0; // 0=Sun..6=Sat
  private viewYear: number;
  private viewMonth: number; // 0..11
  private midnightTimerId: number | null = null;
  private suspended = false;
  private lastDayKey = '';
  private titleTapCount = 0;
  private titleTapResetId: number | null = null;
  private easterFlashTimerId: number | null = null;
  private easterFlashActive = false;

  constructor(
    titleEl: HTMLElement,
    weekdaysEl: HTMLElement,
    daysEl: HTMLElement,
    prevBtn: HTMLElement,
    nextBtn: HTMLElement,
    onNavigate?: (year: number, month: number) => void
  ) {
    this.titleEl = titleEl;
    this.weekdaysEl = weekdaysEl;
    this.daysEl = daysEl;

    const now = new Date();
    this.viewYear = now.getFullYear();
    this.viewMonth = now.getMonth();

    prevBtn.addEventListener('click', () => {
      this.stepMonth(-1);
      onNavigate?.(this.viewYear, this.viewMonth);
    });

    nextBtn.addEventListener('click', () => {
      this.stepMonth(1);
      onNavigate?.(this.viewYear, this.viewMonth);
    });

    this.titleEl.addEventListener('click', () => {
      this.titleTapCount++;
      if (this.titleTapResetId !== null) {
        window.clearTimeout(this.titleTapResetId);
      }
      this.titleTapResetId = window.setTimeout(() => {
        this.titleTapCount = 0;
        this.titleTapResetId = null;
      }, 1500);

      if (this.titleTapCount >= 5) {
        this.titleTapCount = 0;
        this.triggerTitleEasterEgg();
        return;
      }

      this.resetToCurrentMonth();
      onNavigate?.(this.viewYear, this.viewMonth);
    });
  }

  public configure(firstDayOfWeek: number): void {
    const clamped = Math.max(0, Math.min(6, Math.trunc(firstDayOfWeek)));
    this.firstDayOfWeek = clamped;
    this.render();
    this.scheduleMidnightCheck();
  }

  public stepMonth(delta: number): void {
    const d = new Date(this.viewYear, this.viewMonth + delta, 1);
    this.viewYear = d.getFullYear();
    this.viewMonth = d.getMonth();
    this.render();
  }

  public resetToCurrentMonth(): void {
    const now = new Date();
    this.viewYear = now.getFullYear();
    this.viewMonth = now.getMonth();
    this.render();
  }

  public setSuspended(suspended: boolean): void {
    this.suspended = suspended;
    if (suspended) {
      if (this.midnightTimerId !== null) {
        window.clearTimeout(this.midnightTimerId);
        this.midnightTimerId = null;
      }
      return;
    }

    const now = new Date();
    const dayKey = `${now.getFullYear()}-${now.getMonth()}-${now.getDate()}`;
    if (dayKey !== this.lastDayKey) {
      this.render();
    }
    this.scheduleMidnightCheck();
  }

  public render(): void {
    const now = new Date();
    const todayYear = now.getFullYear();
    const todayMonth = now.getMonth();
    const todayDate = now.getDate();
    this.lastDayKey = `${todayYear}-${todayMonth}-${todayDate}`;

    if (!this.easterFlashActive) {
      this.titleEl.textContent = `${MONTH_NAMES[this.viewMonth] ?? ''} ${this.viewYear}`;
    }

    this.weekdaysEl.innerHTML = '';
    for (let i = 0; i < 7; i++) {
      const idx = (this.firstDayOfWeek + i) % 7;
      const cell = document.createElement('div');
      cell.className = 'cal-weekday';
      cell.textContent = WEEKDAY_NAMES[idx] ?? '';
      this.weekdaysEl.appendChild(cell);
    }

    const firstWeekday = new Date(this.viewYear, this.viewMonth, 1).getDay();
    const leadingEmpty = (firstWeekday - this.firstDayOfWeek + 7) % 7;
    // Accurately handles month lengths and leap years (e.g. Feb 29 on 2024/2028, Feb 28 on 1900/2100)
    const daysInMonth = new Date(this.viewYear, this.viewMonth + 1, 0).getDate();

    this.daysEl.innerHTML = '';
    for (let i = 0; i < leadingEmpty; i++) {
      const empty = document.createElement('div');
      empty.className = 'cal-day empty';
      empty.textContent = '';
      this.daysEl.appendChild(empty);
    }

    for (let day = 1; day <= daysInMonth; day++) {
      const cell = document.createElement('div');
      const isToday =
        this.viewYear === todayYear &&
        this.viewMonth === todayMonth &&
        day === todayDate;
      cell.className = isToday ? 'cal-day today' : 'cal-day';
      cell.textContent = String(day);
      if (this.viewYear === 1995 && this.viewMonth === 7 && day === 24) {
        cell.title = 'Windows 95 release day';
      } else if (this.viewYear === 1985 && this.viewMonth === 10 && day === 20) {
        cell.title = 'Windows 1.0 release day';
      }
      this.daysEl.appendChild(cell);
    }
  }

  private triggerTitleEasterEgg(): void {
    if (this.easterFlashTimerId !== null) {
      window.clearTimeout(this.easterFlashTimerId);
    }
    this.easterFlashActive = true;
    this.titleEl.textContent = 'KAROS // KARTIK+OS';
    this.titleEl.classList.add('easter-flash');
    this.easterFlashTimerId = window.setTimeout(() => {
      this.easterFlashActive = false;
      this.easterFlashTimerId = null;
      this.titleEl.classList.remove('easter-flash');
      this.titleEl.textContent = `${MONTH_NAMES[this.viewMonth] ?? ''} ${this.viewYear}`;
    }, 1800);
  }

  private scheduleMidnightCheck(): void {
    if (this.midnightTimerId !== null) {
      window.clearTimeout(this.midnightTimerId);
      this.midnightTimerId = null;
    }
    if (this.suspended) return;

    const now = new Date();
    const nextMidnight = new Date(now.getFullYear(), now.getMonth(), now.getDate() + 1, 0, 0, 1);
    const delayMs = Math.max(1000, nextMidnight.getTime() - now.getTime());
    // Clamp setTimeout max (24h is well within 32-bit int)
    this.midnightTimerId = window.setTimeout(() => {
      const prevToday = this.lastDayKey;
      const currentNow = new Date();
      const currentKey = `${currentNow.getFullYear()}-${currentNow.getMonth()}-${currentNow.getDate()}`;
      if (prevToday !== currentKey) {
        this.viewYear = currentNow.getFullYear();
        this.viewMonth = currentNow.getMonth();
        this.render();
      }
      this.scheduleMidnightCheck();
    }, delayMs);
  }
}
