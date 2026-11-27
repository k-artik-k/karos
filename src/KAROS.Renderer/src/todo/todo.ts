import type { TodoItemDto } from '../types';

export interface TodoHostCallbacks {
  onRequestAdd(anchorRect: DOMRect): void;
  onRequestEdit(id: number, currentText: string, anchorRect: DOMRect): void;
  onComplete(id: number): void;
  onDelete(id: number): void;
}

export class TodoWidget {
  private readonly listEl: HTMLElement;
  private readonly inlineHostEl: HTMLElement;
  private readonly callbacks: TodoHostCallbacks;
  private tasks: TodoItemDto[] = [];

  constructor(
    listEl: HTMLElement,
    inlineHostEl: HTMLElement,
    addBtn: HTMLElement,
    callbacks: TodoHostCallbacks
  ) {
    this.listEl = listEl;
    this.inlineHostEl = inlineHostEl;
    this.callbacks = callbacks;

    addBtn.addEventListener('click', () => {
      const rect = this.inlineHostEl.getBoundingClientRect();
      const fallback = this.listEl.getBoundingClientRect();
      const targetRect = rect.width > 10 && rect.height > 10 ? rect : fallback;
      this.callbacks.onRequestAdd(targetRect);
    });
  }

  public setTasks(tasks: TodoItemDto[]): void {
    this.tasks = tasks;
    this.render();
  }

  public scrollBy(deltaY: number): void {
    this.listEl.scrollTop += deltaY;
  }

  private render(): void {
    this.listEl.innerHTML = '';

    if (this.tasks.length === 0) {
      const empty = document.createElement('div');
      empty.className = 'todo-empty';
      empty.textContent = 'No active tasks. Click + or type "todo add ..." in terminal.';
      this.listEl.appendChild(empty);
      return;
    }

    for (const task of this.tasks) {
      const row = document.createElement('div');
      row.className = 'todo-item';
      row.dataset.taskId = String(task.id);

      const circleBtn = document.createElement('button');
      circleBtn.type = 'button';
      circleBtn.className = 'todo-circle-btn';
      circleBtn.title = 'Mark completed (moves to logs)';
      circleBtn.setAttribute('aria-label', `Complete ${task.text}`);
      circleBtn.addEventListener('click', () => this.callbacks.onComplete(task.id));

      const textSpan = document.createElement('span');
      textSpan.className = 'todo-item-text';
      textSpan.textContent = task.text;
      textSpan.title = task.text;

      const actions = document.createElement('div');
      actions.className = 'todo-item-actions';

      const editBtn = document.createElement('button');
      editBtn.type = 'button';
      editBtn.className = 'win-btn todo-mini-btn';
      editBtn.textContent = 'Edit';
      editBtn.title = 'Edit task';
      editBtn.addEventListener('click', () => {
        const rect = row.getBoundingClientRect();
        this.callbacks.onRequestEdit(task.id, task.text, rect);
      });

      const delBtn = document.createElement('button');
      delBtn.type = 'button';
      delBtn.className = 'win-btn todo-mini-btn';
      delBtn.textContent = 'X';
      delBtn.title = 'Delete task';
      delBtn.addEventListener('click', () => this.callbacks.onDelete(task.id));

      actions.appendChild(editBtn);
      actions.appendChild(delBtn);

      row.appendChild(circleBtn);
      row.appendChild(textSpan);
      row.appendChild(actions);

      this.listEl.appendChild(row);
    }
  }
}
