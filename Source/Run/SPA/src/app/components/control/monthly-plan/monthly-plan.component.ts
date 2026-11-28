import { Component, OnInit, computed, inject, output, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { MatCardModule } from '@angular/material/card';
import { MatButtonModule } from '@angular/material/button';
import { MatIconModule } from '@angular/material/icon';
import { MatInputModule } from '@angular/material/input';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatTooltipModule } from '@angular/material/tooltip';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatSnackBar, MatSnackBarModule } from '@angular/material/snack-bar';
import { MatDialog, MatDialogModule } from '@angular/material/dialog';
import { BaseChartDirective } from 'ng2-charts';
import { ChartConfiguration, ChartDataset } from 'chart.js';
import { firstValueFrom } from 'rxjs';

import { CashFlowScheduleService } from '../../../shared/services/cashflow-schedule.service';
import {
  CashFlowItemType,
  CashFlowSource,
  MonthlyPlanItem,
  MonthlyPlanResponse,
  PLAN_CATEGORIES,
} from '../../../models/cashflow-schedule';
import { ConfirmDialogComponent } from '../../../shared/components/confirm-dialog/confirm-dialog.component';
import { MoneyPipe, NumPipe, formatMoney } from '../../../shared/pipes/money.pipe';
import { TranslatePipe } from '../../../shared/i18n/translate.pipe';
import { LanguageService } from '../../../shared/i18n/language.service';

const PALETTE = ['#14b8a6', '#6366f1', '#f59e0b', '#f43f5e', '#06b6d4', '#8b5cf6', '#10b981', '#ec4899', '#84cc16', '#3b82f6'];

interface EditState {
  id: string;
  name: string;
  category: string;
  amount: number;
  from: string; // yyyy-mm
}

function ym(year: number, month: number): string {
  return `${year}-${String(month).padStart(2, '0')}`;
}

function parseYm(value: string): { year: number; month: number } | null {
  const [y, m] = (value ?? '').split('-').map(Number);
  return y && m >= 1 && m <= 12 ? { year: y, month: m } : null;
}

/**
 * The recurring monthly plan: what goes out each month by category, with values that change "from a month on"
 * instead of items that silently expire after N months.
 */
@Component({
  selector: 'app-monthly-plan',
  standalone: true,
  imports: [
    FormsModule, MatCardModule, MatButtonModule, MatIconModule, MatInputModule, MatFormFieldModule, MatTooltipModule,
    MatProgressSpinnerModule, MatSnackBarModule, MatDialogModule, BaseChartDirective, MoneyPipe, NumPipe, TranslatePipe,
  ],
  templateUrl: './monthly-plan.component.html',
  styleUrl: './monthly-plan.component.scss',
})
export class MonthlyPlanComponent implements OnInit {
  private readonly service = inject(CashFlowScheduleService);
  private readonly snackBar = inject(MatSnackBar);
  private readonly dialog = inject(MatDialog);
  private readonly lang = inject(LanguageService);

  /** Emitted after any change so the parent can refresh its simulation. */
  readonly changed = output<void>();

  readonly categories = PLAN_CATEGORIES;

  loading = signal(false);
  saving = signal(false);
  plan = signal<MonthlyPlanResponse | null>(null);
  month = signal(ym(new Date().getFullYear(), new Date().getMonth() + 1));
  /** Item being edited inline; its fields live in `editModel` (plain object, so ngModel can write to it). */
  editId = signal<string | null>(null);
  editModel: EditState = { id: '', name: '', category: '', amount: 0, from: '' };

  addForm = { name: '', category: '', amount: null as number | null, from: this.month() };

  readonly groups = computed(() => {
    const p = this.plan();
    if (!p) return [];
    return p.categories.map((c, i) => ({
      ...c,
      color: PALETTE[i % PALETTE.length],
      items: p.items.filter(it => it.category.localeCompare(c.category, undefined, { sensitivity: 'accent' }) === 0),
    }));
  });

  readonly knownCategories = computed(() => {
    const fromPlan = this.plan()?.categories.map(c => c.category) ?? [];
    return [...new Set([...fromPlan, ...PLAN_CATEGORIES])];
  });

  readonly doughnut = computed<ChartConfiguration<'doughnut'>['data']>(() => {
    const g = this.groups();
    return {
      labels: g.map(c => c.category),
      datasets: [{ data: g.map(c => c.total), backgroundColor: g.map(c => c.color), borderWidth: 0 }],
    };
  });

  readonly stacked = computed<ChartConfiguration<'bar'>['data']>(() => {
    this.lang.lang();
    const p = this.plan();
    if (!p) return { labels: [], datasets: [] };
    const g = this.groups();
    const labels = p.months.map(m => this.lang.monthLabel(m.year, m.month));
    const datasets: ChartDataset<'bar' | 'line'>[] = g.map(c => ({
      label: c.category,
      data: p.months.map(m => m.byCategory[c.category] ?? 0),
      backgroundColor: c.color,
      stack: 'out',
    }));
    // Categories that only start later in the year.
    const later = new Set<string>();
    p.months.forEach(m => Object.keys(m.byCategory).forEach(k => {
      if (!g.some(c => c.category === k)) later.add(k);
    }));
    [...later].forEach((k, i) => datasets.push({
      label: k,
      data: p.months.map(m => m.byCategory[k] ?? 0),
      backgroundColor: PALETTE[(g.length + i) % PALETTE.length],
      stack: 'out',
    }));
    if (p.months.some(m => m.cardInstallments > 0)) {
      datasets.push({ label: this.lang.t('plan.card'), data: p.months.map(m => m.cardInstallments), backgroundColor: '#94a3b8', stack: 'out' });
    }
    if (p.hasIncomeProfile) {
      datasets.push({
        label: this.lang.t('plan.income'),
        data: p.months.map(m => m.income),
        type: 'line',
        borderColor: '#10b981',
        backgroundColor: '#10b981',
        borderWidth: 2,
        pointRadius: 2,
      });
    }
    // Mixed bar + line chart: Chart.js accepts per-dataset types.
    return { labels, datasets } as ChartConfiguration<'bar'>['data'];
  });

  readonly doughnutOptions: ChartConfiguration<'doughnut'>['options'] = {
    responsive: true,
    maintainAspectRatio: false,
    cutout: '60%',
    plugins: {
      legend: { display: false },
      tooltip: { callbacks: { label: c => `${c.label}: ${formatMoney(Number(c.raw), 'BRL', this.lang.lang(), 0)}` } },
    },
  };

  readonly barOptions: ChartConfiguration<'bar'>['options'] = {
    responsive: true,
    maintainAspectRatio: false,
    plugins: {
      legend: { position: 'bottom', labels: { boxWidth: 12 } },
      tooltip: { mode: 'index', intersect: false, callbacks: { label: c => `${c.dataset.label}: ${formatMoney(Number(c.raw), 'BRL', this.lang.lang(), 0)}` } },
    },
    scales: {
      x: { stacked: true, grid: { display: false } },
      y: { stacked: true, beginAtZero: true, grid: { color: 'rgba(148,163,184,0.12)' }, ticks: { callback: v => formatMoney(Number(v), 'BRL', this.lang.lang(), 0) } },
    },
  };

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    const m = parseYm(this.month());
    if (!m) return;
    this.loading.set(true);
    try {
      this.plan.set(await this.service.getPlan(m.year, m.month));
    } catch {
      this.snackBar.open(this.lang.t('dash.loadError'), 'OK', { duration: 4000 });
    } finally {
      this.loading.set(false);
    }
  }

  setMonth(value: string): void {
    if (!parseYm(value)) return;
    this.month.set(value.slice(0, 7));
    this.addForm.from = this.month();
    this.cancelEdit();
    void this.load();
  }

  endLabel(item: MonthlyPlanItem): string {
    if (item.openEnded || !item.endYear || !item.endMonth) return this.lang.t('plan.openEnded');
    return this.lang.tf('plan.endsIn', { date: this.lang.monthLabel(item.endYear, item.endMonth) });
  }

  endingSoonText(n: number): string {
    return this.lang.tf('plan.endingSoon', { n });
  }

  usdText(rate: number): string {
    return this.lang.tf('plan.usdUsed', { rate: formatMoney(rate, 'BRL', this.lang.lang(), 4) });
  }

  startEdit(item: MonthlyPlanItem): void {
    this.editModel = { id: item.id, name: item.name, category: item.category === 'Outros' ? '' : item.category, amount: item.amount, from: this.month() };
    this.editId.set(item.id);
  }

  cancelEdit(): void {
    this.editId.set(null);
  }

  async saveEdit(): Promise<void> {
    const e = this.editModel;
    const from = parseYm(e.from);
    const amount = Number(e.amount);
    if (!this.editId() || !from || !(amount >= 0) || !e.name.trim()) return;
    await this.run(async () => {
      await this.service.changeFrom(e.id, { ...from, amount, name: e.name.trim(), category: e.category.trim() });
      this.cancelEdit();
    });
  }

  /** Stop the item from the edit month on: it ends the month before. */
  async stopFrom(): Promise<void> {
    const e = this.editModel;
    const from = parseYm(e.from);
    if (!this.editId() || !from) return;
    const label = this.lang.monthLabel(from.year, from.month);
    if (!(await this.confirm(this.lang.t('plan.end'), this.lang.tf('plan.endConfirm', { name: e.name, date: label }), false))) return;
    const prev = new Date(from.year, from.month - 2, 1);
    await this.run(async () => {
      await this.service.endAt(e.id, prev.getFullYear(), prev.getMonth() + 1);
      this.cancelEdit();
    });
  }

  async makeOpenEnded(item: MonthlyPlanItem): Promise<void> {
    await this.run(async () => {
      const full = await this.service.getById(item.id);
      await this.service.update(item.id, { ...full, numberOfMonths: 0 });
    });
  }

  async remove(item: MonthlyPlanItem): Promise<void> {
    if (!(await this.confirm(this.lang.t('plan.delete'), this.lang.tf('plan.deleteConfirm', { name: item.name }), true))) return;
    await this.run(async () => {
      await this.service.delete(item.id);
      this.cancelEdit();
    });
  }

  async add(): Promise<void> {
    const from = parseYm(this.addForm.from);
    const amount = Number(this.addForm.amount);
    if (!this.addForm.name.trim() || !from || !(amount > 0)) return;
    await this.run(async () => {
      await this.service.create({
        name: this.addForm.name.trim(),
        category: this.addForm.category.trim() || null,
        itemType: CashFlowItemType.Expense,
        amountPerMonth: -Math.abs(amount),
        startYear: from.year,
        startMonth: from.month,
        numberOfMonths: 0,
        source: CashFlowSource.Manual,
        displayOrder: 0,
      });
      this.addForm = { name: '', category: this.addForm.category, amount: null, from: this.addForm.from };
    });
  }

  private async run(work: () => Promise<void>): Promise<void> {
    this.saving.set(true);
    try {
      await work();
      this.snackBar.open(this.lang.t('plan.saved'), 'OK', { duration: 2500 });
      await this.load();
      this.changed.emit();
    } catch (err) {
      const e = err as { error?: { errors?: { message?: string }[] } };
      this.snackBar.open(e?.error?.errors?.[0]?.message || this.lang.t('plan.error'), 'OK', { duration: 5000 });
    } finally {
      this.saving.set(false);
    }
  }

  private async confirm(title: string, message: string, destructive: boolean): Promise<boolean> {
    const ref = this.dialog.open(ConfirmDialogComponent, {
      width: '420px',
      data: {
        title,
        message,
        destructive,
        confirmLabel: destructive ? this.lang.t('plan.delete') : this.lang.t('plan.save'),
        cancelLabel: this.lang.t('plan.cancel'),
      },
    });
    return !!(await firstValueFrom(ref.afterClosed()));
  }
}
