import { Component, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { MatCardModule } from '@angular/material/card';
import { MatIconModule } from '@angular/material/icon';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatButtonModule } from '@angular/material/button';
import { MatTooltipModule } from '@angular/material/tooltip';
import { BaseChartDirective } from 'ng2-charts';
import { ChartConfiguration } from 'chart.js';

import { MoneyPipe, NumPipe, formatMoney } from '../../../shared/pipes/money.pipe';
import { TranslatePipe } from '../../../shared/i18n/translate.pipe';
import { LanguageService } from '../../../shared/i18n/language.service';
import {
  addMonths,
  futureValue,
  monthsToTarget,
  monthsUntil,
  nextMilestone,
  projectSeries,
  requiredMonthly,
} from '../../../shared/utils/goal-math';

const StorageKey = 'wl-goal-calc';

interface SavedGoal {
  target?: number;
  monthly?: number;
  rate?: number;
  byDate?: string;
}

/** "Nesse ritmo": when do I reach X, how much will I have, and how much per month do I need. */
@Component({
  selector: 'app-goal-calculator',
  standalone: true,
  imports: [
    FormsModule, MatCardModule, MatIconModule, MatFormFieldModule, MatInputModule, MatButtonModule, MatTooltipModule,
    BaseChartDirective, MoneyPipe, NumPipe, TranslatePipe,
  ],
  template: `
    <mat-card class="goal-card">
      <mat-card-header>
        <mat-icon mat-card-avatar class="goal-avatar">flag</mat-icon>
        <mat-card-title>{{ 'goal.title' | t }}</mat-card-title>
        <mat-card-subtitle>{{ 'goal.sub' | t }}</mat-card-subtitle>
      </mat-card-header>
      <mat-card-content>
        <div class="goal-inputs">
          <mat-form-field appearance="outline" subscriptSizing="dynamic">
            <mat-label>{{ 'goal.target' | t }}</mat-label>
            <input matInput type="number" min="0" step="1000" [ngModel]="target()" (ngModelChange)="set('target', $event)">
          </mat-form-field>
          <mat-form-field appearance="outline" subscriptSizing="dynamic">
            <mat-label>{{ 'goal.monthly' | t }}</mat-label>
            <input matInput type="number" step="100" [ngModel]="monthly()" (ngModelChange)="set('monthly', $event)">
            @if (surplus() != null && monthly() !== round(surplus()!)) {
              <button matSuffix mat-icon-button type="button" (click)="useSurplus()" [matTooltip]="'goal.useSurplus' | t">
                <mat-icon>restart_alt</mat-icon>
              </button>
            }
          </mat-form-field>
          <mat-form-field appearance="outline" subscriptSizing="dynamic">
            <mat-label>{{ 'goal.rate' | t }}</mat-label>
            <input matInput type="number" step="0.1" [ngModel]="rate()" (ngModelChange)="set('rate', $event)">
          </mat-form-field>
          <mat-form-field appearance="outline" subscriptSizing="dynamic">
            <mat-label>{{ 'goal.byDate' | t }}</mat-label>
            <input matInput type="month" [ngModel]="byDate()" (ngModelChange)="set('byDate', $event)">
          </mat-form-field>
        </div>

        <div class="goal-results">
          <div class="goal-main">
            @if (reachMonths() === 0) {
              <strong>{{ 'goal.already' | t }}</strong>
            } @else if (reachMonths() == null) {
              <strong class="neg">{{ 'goal.never' | t }}</strong>
            } @else {
              <span>{{ reachLabel() }}</span>
              <strong>{{ reachMonths() }} {{ 'goal.months' | t }}</strong>
              <span class="muted">
                @if (reachMonths()! >= 12) { (≈ {{ reachMonths()! / 12 | num:1 }} {{ 'goal.years' | t }}) · }
                {{ reachDateLabel() }}
              </span>
            }
          </div>
          <div class="goal-stats">
            <div><span class="label">{{ 'goal.in12' | t }}</span><span class="value">{{ in12() | money }}</span></div>
            <div><span class="label">{{ 'goal.in24' | t }}</span><span class="value">{{ in24() | money }}</span></div>
            <div><span class="label">{{ 'goal.in60' | t }}</span><span class="value">{{ in60() | money }}</span></div>
            <div class="need">
              <span class="label">{{ needLabel() }}</span>
              <span class="value">{{ need() | money }}{{ 'goal.perMonth' | t }}</span>
            </div>
          </div>
        </div>

        <div class="goal-chart">
          <canvas baseChart type="line" [data]="chartData()" [options]="chartOptions"></canvas>
        </div>

        <p class="goal-foot">
          {{ 'goal.defaultsFrom' | t }}
          @if (pace() != null) {
            <span [matTooltip]="'goal.historyPaceHint' | t">
              · {{ 'goal.historyPace' | t }}: {{ pace() | money }}{{ 'goal.perMonth' | t }}
            </span>
          }
        </p>
      </mat-card-content>
    </mat-card>
  `,
  styles: `
    .goal-card { margin-bottom: 1rem; }
    .goal-avatar { color: var(--wl-accent-amber); font-size: 32px; width: 40px; height: 40px; display: grid; place-items: center; }
    .goal-inputs { display: grid; grid-template-columns: repeat(auto-fit, minmax(170px, 1fr)); gap: .75rem; margin: .5rem 0 1rem; }
    .goal-results { display: grid; grid-template-columns: minmax(220px, 1fr) 2fr; gap: 1rem; align-items: stretch; }
    @media (max-width: 760px) { .goal-results { grid-template-columns: 1fr; } }
    .goal-main {
      display: flex; flex-direction: column; justify-content: center; gap: .15rem; padding: 1rem;
      border-radius: var(--wl-radius); background: color-mix(in srgb, var(--wl-accent-amber) 12%, var(--mat-sys-surface-container));
      strong { font-size: 1.9rem; font-weight: 800; letter-spacing: -.02em; }
    }
    .goal-stats { display: grid; grid-template-columns: repeat(auto-fit, minmax(150px, 1fr)); gap: .5rem; }
    .goal-stats > div {
      display: flex; flex-direction: column; gap: .15rem; padding: .7rem .85rem;
      border-radius: var(--wl-radius); background: var(--mat-sys-surface-container);
    }
    .goal-stats .need { background: color-mix(in srgb, var(--wl-accent) 10%, var(--mat-sys-surface-container)); }
    .label { font-size: .78rem; color: var(--mat-sys-on-surface-variant); }
    .value { font-weight: 700; font-size: 1.05rem; }
    .muted { color: var(--mat-sys-on-surface-variant); font-size: .85rem; }
    .neg { color: var(--wl-loss); font-size: 1.1rem !important; }
    .goal-chart { position: relative; height: 220px; margin-top: 1rem; }
    .goal-foot { margin: .5rem 0 0; font-size: .78rem; color: var(--mat-sys-on-surface-variant); }
  `,
})
export class GoalCalculatorComponent {
  private readonly lang = inject(LanguageService);

  /** Current portfolio in BRL. */
  readonly total = input.required<number>();
  /** Suggested yearly return (after IR). */
  readonly defaultRate = input<number | null>(null);
  /** Monthly plan surplus (income − expenses). */
  readonly surplus = input<number | null>(null);
  /** Average monthly change of the net-worth history, when there is enough of it. */
  readonly pace = input<number | null>(null);

  private readonly saved = signal<SavedGoal>(this.readSaved());

  readonly target = computed(() => this.saved().target ?? nextMilestone(this.total()));
  readonly monthly = computed(() => this.saved().monthly ?? this.round(this.surplus() ?? 0));
  readonly rate = computed(() => this.saved().rate ?? Math.round((this.defaultRate() ?? 10) * 10) / 10);
  readonly byDate = computed(() => {
    if (this.saved().byDate) return this.saved().byDate!;
    const d = addMonths(24);
    return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}`;
  });

  readonly reachMonths = computed(() =>
    monthsToTarget(this.total(), this.monthly(), this.rate(), this.target()));
  readonly in12 = computed(() => futureValue(this.total(), this.monthly(), this.rate(), 12));
  readonly in24 = computed(() => futureValue(this.total(), this.monthly(), this.rate(), 24));
  readonly in60 = computed(() => futureValue(this.total(), this.monthly(), this.rate(), 60));
  readonly need = computed(() =>
    requiredMonthly(this.total(), this.target(), this.rate(), monthsUntil(this.byDate())));

  readonly reachLabel = computed(() =>
    this.lang.tf('goal.reachIn', { target: formatMoney(this.target(), 'BRL', this.lang.lang(), 0) }));
  readonly reachDateLabel = computed(() => {
    const m = this.reachMonths();
    if (m == null) return '';
    const d = addMonths(m);
    return this.lang.monthLabel(d.getFullYear(), d.getMonth() + 1);
  });
  readonly needLabel = computed(() => {
    const [y, mo] = this.byDate().split('-').map(Number);
    return this.lang.tf('goal.needMonthly', {
      target: formatMoney(this.target(), 'BRL', this.lang.lang(), 0),
      date: y && mo ? this.lang.monthLabel(y, mo) : this.byDate(),
    });
  });

  readonly chartData = signal<ChartConfiguration<'line'>['data']>({ labels: [], datasets: [] });

  readonly chartOptions: ChartConfiguration<'line'>['options'] = {
    responsive: true,
    maintainAspectRatio: false,
    animation: false,
    plugins: { legend: { position: 'bottom', labels: { boxWidth: 12, usePointStyle: true } }, tooltip: { mode: 'index', intersect: false } },
    interaction: { mode: 'nearest', axis: 'x', intersect: false },
    scales: {
      y: { grid: { color: 'rgba(148,163,184,0.12)' }, ticks: { callback: v => formatMoney(Number(v), 'BRL', this.lang.lang(), 0) } },
      x: { grid: { display: false }, ticks: { maxRotation: 0, autoSkip: true, maxTicksLimit: 8 } },
    },
    elements: { point: { radius: 0, hoverRadius: 4 } },
  };

  constructor() {
    effect(() => {
      const reach = this.reachMonths();
      const horizon = Math.min(120, Math.max(24, (reach ?? 60) + 6));
      const series = projectSeries(this.total(), this.monthly(), this.rate(), horizon);
      const target = this.target();
      this.lang.lang(); // rebuild labels when the language changes
      untracked(() => {
        const labels = series.map((_, i) => {
          const d = addMonths(i);
          return this.lang.monthLabel(d.getFullYear(), d.getMonth() + 1);
        });
        this.chartData.set({
          labels,
          datasets: [
            {
              label: this.lang.t('goal.series'),
              data: series.map(v => Math.round(v)),
              borderColor: '#f59e0b',
              backgroundColor: 'rgba(245, 158, 11, 0.15)',
              fill: true,
              tension: 0.3,
              borderWidth: 2.5,
            },
            {
              label: this.lang.t('goal.targetLine'),
              data: series.map(() => target),
              borderColor: '#14b8a6',
              borderDash: [6, 4],
              borderWidth: 1.5,
              fill: false,
            },
          ],
        });
      });
    });
  }

  round(v: number): number {
    return Math.round(v);
  }

  set(field: keyof SavedGoal, value: number | string): void {
    const next: SavedGoal = { ...this.saved() };
    if (field === 'byDate') {
      next.byDate = typeof value === 'string' && /^\d{4}-\d{2}/.test(value) ? value.slice(0, 7) : undefined;
    } else {
      const n = Number(value);
      next[field] = value === '' || value == null || !Number.isFinite(n) ? undefined : n;
    }
    this.saved.set(next);
    this.persist(next);
  }

  useSurplus(): void {
    const next = { ...this.saved(), monthly: undefined };
    this.saved.set(next);
    this.persist(next);
  }

  private persist(v: SavedGoal): void {
    try {
      localStorage.setItem(StorageKey, JSON.stringify(v));
    } catch {
      /* storage blocked */
    }
  }

  private readSaved(): SavedGoal {
    try {
      const raw = localStorage.getItem(StorageKey);
      const v = raw ? JSON.parse(raw) : {};
      return v && typeof v === 'object' ? v : {};
    } catch {
      return {};
    }
  }
}
