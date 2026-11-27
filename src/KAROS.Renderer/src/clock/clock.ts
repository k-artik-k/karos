export class ClockWidget {
  private readonly displayEl: HTMLElement;
  private timerId: number | null = null;
  private use24Hour = true;
  private suspended = false;
  private lastRendered = '';

  constructor(displayEl: HTMLElement) {
    this.displayEl = displayEl;
  }

  public configure(use24Hour: boolean): void {
    if (this.use24Hour !== use24Hour) {
      this.use24Hour = use24Hour;
      this.lastRendered = '';
    }
    this.renderAndSchedule();
  }

  public setSuspended(suspended: boolean): void {
    this.suspended = suspended;
    if (suspended) {
      if (this.timerId !== null) {
        window.clearTimeout(this.timerId);
        this.timerId = null;
      }
      return;
    }
    this.lastRendered = '';
    this.renderAndSchedule();
  }

  public refreshNow(): void {
    this.lastRendered = '';
    this.renderAndSchedule();
  }

  private renderAndSchedule(): void {
    if (this.timerId !== null) {
      window.clearTimeout(this.timerId);
      this.timerId = null;
    }

    const now = new Date();
    const formatted = this.formatTime(now);
    if (formatted !== this.lastRendered) {
      this.lastRendered = formatted;
      if (this.use24Hour) {
        this.displayEl.innerHTML = `<span class="clock-digits">${formatted}</span>`;
      } else {
        const [hm, ampm] = formatted.split(' ');
        this.displayEl.innerHTML = `<span class="clock-digits">${hm}</span><span class="clock-ampm">${ampm ?? ''}</span>`;
      }
    }

    if (this.suspended) return;

    // Update strictly when the displayed minute changes
    const msUntilNextMinute = (60 - now.getSeconds()) * 1000 - now.getMilliseconds() + 30;
    this.timerId = window.setTimeout(() => this.renderAndSchedule(), Math.max(250, msUntilNextMinute));
  }

  private formatTime(date: Date): string {
    const minutes = String(date.getMinutes()).padStart(2, '0');
    const hours24 = date.getHours();
    if (this.use24Hour) {
      return `${String(hours24).padStart(2, '0')}:${minutes}`;
    }
    const suffix = hours24 >= 12 ? 'PM' : 'AM';
    const hours12 = hours24 % 12 === 0 ? 12 : hours24 % 12;
    return `${hours12}:${minutes} ${suffix}`;
  }
}
