import { Component, computed, inject, input } from '@angular/core';
import { DatePipe } from '@angular/common';
import { RouterLink } from '@angular/router';
import { MatCardModule } from '@angular/material/card';
import { MatIconModule } from '@angular/material/icon';
import { MatButtonModule } from '@angular/material/button';
import { MatTooltipModule } from '@angular/material/tooltip';
import { BaseChartDirective } from 'ng2-charts';
import { ChartConfiguration } from 'chart.js';

import { DashboardResponse, STALE_AFTER_DAYS } from '../../../models/dashboard';
import { MonthlyPlanResponse } from '../../../models/cashflow-schedule';
import { PortfolioSnapshot } from '../../../models/portfolio';
import { MoneyPipe, NumPipe, formatMoney } from '../../../shared/pipes/money.pipe';
import { TranslatePipe } from '../../../shared/i18n/translate.pipe';
import { LanguageService } from '../../../shared/i18n/language.service';

const PALETTE = ['#14b8a6', '#6366f1', '#f59e0b', '#f43f5e', '#06b6d4', '#8b5cf6', '#10b981', '#ec4899', '#84cc16', '#3b82f6'];

/** Monthly plan, liquidity ladder, net-worth history and the net-rate ranking. */
@Component({
  selector: 'app-wealth-panels',
  standalone: true,
  imports: [DatePipe, RouterLink, MatCardModule, MatIconModule, MatButtonModule, MatTooltipModule, BaseChartDirective, MoneyPipe, NumPipe, TranslatePipe],
  template: `
    <div class="wp-grid">
      <!-- Monthly plan -->
      <mat-card class="wp-card">
        <mat-card-header>
          <mat-icon mat-card-avatar class="wp-avatar plan">receipt_long</mat-icon>
          <mat-card-title>{{ 'planCard.title' | t }}</mat-card-title>
          <mat-card-subtitle>{{ 'planCard.sub' | t }}</mat-card-subtitle>
        </mat-card-header>
        <mat-card-content>
          @if (plan(); as p) {
            @if (p.items.length) {
              <div class="plan-sum">
                <div><span class="label">{{ 'plan.income' | t }}</span><span class="value pos">{{ p.incomeNet + p.extraIncome + p.otherIncome | money }}</span></div>
                <div><span class="label">{{ 'plan.expenses' | t }}</span><span class="value neg">{{ p.totalExpenses | money }}</span></div>
                @if (p.cardInstallments) {
                  <div><span class="label">{{ 'plan.card' | t }}</span><span class="value neg">{{ p.cardInstallments | money }}</span></div>
                }
                <div><span class="label">{{ 'plan.surplus' | t }}</span>
                  <span class="value" [class.pos]="p.surplus >= 0" [class.neg]="p.surplus < 0">{{ p.surplus | money }}</span></div>
              </div>
              <div class="plan-body">
                <div class="chart-box"><canvas baseChart type="doughnut" [data]="planChart()" [options]="doughnutOptions"></canvas></div>
                <ul class="plan-cats">
                  @for (c of p.categories; track c.category; let i = $index) {
                    <li>
                      <span class="dot" [style.background]="color(i)"></span>
                      <span class="name">{{ c.category }}</span>
                      <span class="amt">{{ c.total | money:'BRL':0 }}</span>
                      <span class="pct">{{ c.sharePercent | num:0 }}%</span>
                    </li>
                  }
                </ul>
              </div>
              @if (!p.hasIncomeProfile) { <p class="hint">{{ 'plan.noIncome' | t }}</p> }
            } @else {
              <p class="hint">{{ 'planCard.empty' | t }}</p>
            }
            <a mat-stroked-button routerLink="/control" class="wp-link"><mat-icon>edit</mat-icon>{{ 'planCard.open' | t }}</a>
          } @else {
            <p class="hint">—</p>
          }
        </mat-card-content>
      </mat-card>

      <!-- Liquidity -->
      <mat-card class="wp-card">
        <mat-card-header>
          <mat-icon mat-card-avatar class="wp-avatar liq">water_drop</mat-icon>
          <mat-card-title>{{ 'liq.title' | t }}</mat-card-title>
          <mat-card-subtitle>{{ 'liq.sub' | t }}</mat-card-subtitle>
        </mat-card-header>
        <mat-card-content>
          <div class="chart-box tall"><canvas baseChart type="bar" [data]="liquidityChart()" [options]="barOptions"></canvas></div>
        </mat-card-content>
      </mat-card>

      <!-- Net worth history -->
      @if (snapshots().length >= 2) {
        <mat-card class="wp-card wide">
          <mat-card-header>
            <mat-icon mat-card-avatar class="wp-avatar hist">timeline</mat-icon>
            <mat-card-title>{{ 'hist.title' | t }}</mat-card-title>
            <mat-card-subtitle>{{ 'hist.sub' | t }}</mat-card-subtitle>
          </mat-card-header>
          <mat-card-content>
            <div class="chart-box tall"><canvas baseChart type="line" [data]="historyChart()" [options]="stackedLineOptions"></canvas></div>
          </mat-card-content>
        </mat-card>
      }

      <!-- Net rates -->
      @if (data().rates.length) {
        <mat-card class="wp-card wide">
          <mat-card-header>
            <mat-icon mat-card-avatar class="wp-avatar rates">military_tech</mat-icon>
            <mat-card-title>{{ 'rates.title' | t }}</mat-card-title>
            <mat-card-subtitle>{{ 'rates.sub' | t }}</mat-card-subtitle>
          </mat-card-header>
          <mat-card-content>
            <div class="table-scroll">
              <table class="rates-table">
                <thead>
                  <tr>
                    <th>{{ 'dash.colInvestment' | t }}</th>
                    <th class="num">{{ 'rates.amount' | t }}</th>
                    <th class="num">{{ 'rates.gross' | t }}</th>
                    <th class="num">{{ 'rates.ir' | t }}</th>
                    <th class="num">{{ 'rates.net' | t }}</th>
                    <th class="num" [matTooltip]="'rates.vsCdiHint' | t">{{ 'rates.vsCdi' | t }}</th>
                    <th>{{ 'rates.liquidity' | t }}</th>
                  </tr>
                </thead>
                <tbody>
                  @for (r of data().rates; track r.investmentId) {
                    <tr>
                      <td>
                        <a [routerLink]="['/investments', r.investmentId]" class="inv">{{ r.name }}</a>
                        <span class="inst">{{ r.institution }}</span>
                        @if (r.daysSinceUpdate > staleDays) {
                          <mat-icon class="stale" [matTooltip]="staleText(r.daysSinceUpdate)">update</mat-icon>
                        }
                      </td>
                      <td class="num">{{ r.amount | money:r.currency }}</td>
                      <td class="num">{{ r.grossAnnualPercent != null ? (r.grossAnnualPercent | num) + '%' : '—' }}</td>
                      <td class="num">{{ r.isIncomeTaxExempt ? ('rates.exempt' | t) : (r.irPercent | num:1) + '%' }}</td>
                      <td class="num strong">{{ r.netAnnualPercent != null ? (r.netAnnualPercent | num) + '%' : '—' }}</td>
                      <td class="num" [class.pos]="(r.netVsCdiPercent ?? 0) >= 100" [class.neg]="r.netVsCdiPercent != null && r.netVsCdiPercent < 100">
                        {{ r.netVsCdiPercent != null ? (r.netVsCdiPercent | num:1) + '%' : '—' }}
                      </td>
                      <td>
                        @switch (r.liquidity) {
                          @case ('maturity') { {{ 'rates.maturity' | t }} {{ r.maturityDate | date:'MMM/yy' }} }
                          @case ('market') { {{ 'rates.market' | t }} }
                          @default { D+0 }
                        }
                      </td>
                    </tr>
                  }
                </tbody>
              </table>
            </div>
          </mat-card-content>
        </mat-card>
      }
    </div>
  `,
  styles: `
    .wp-grid { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: 1rem; margin-bottom: 1rem; }
    @media (max-width: 900px) { .wp-grid { grid-template-columns: 1fr; } }
    .wp-card.wide { grid-column: 1 / -1; }
    .wp-avatar { font-size: 30px; width: 40px; height: 40px; display: grid; place-items: center; }
    .wp-avatar.plan { color: var(--wl-accent-rose); }
    .wp-avatar.liq { color: var(--wl-accent-sky); }
    .wp-avatar.hist { color: var(--wl-accent-purple); }
    .wp-avatar.rates { color: var(--wl-accent-amber); }
    .chart-box { position: relative; height: 200px; }
    .chart-box.tall { height: 260px; }
    .plan-sum { display: grid; grid-template-columns: repeat(auto-fit, minmax(120px, 1fr)); gap: .5rem; margin: .5rem 0 1rem; }
    .plan-sum > div { display: flex; flex-direction: column; padding: .55rem .7rem; border-radius: var(--wl-radius); background: var(--mat-sys-surface-container); }
    .plan-body { display: grid; grid-template-columns: 180px 1fr; gap: 1rem; align-items: center; }
    @media (max-width: 520px) { .plan-body { grid-template-columns: 1fr; } }
    .plan-cats { list-style: none; margin: 0; padding: 0; display: flex; flex-direction: column; gap: .3rem; }
    .plan-cats li { display: grid; grid-template-columns: 12px 1fr auto 3rem; gap: .5rem; align-items: center; font-size: .88rem; }
    .dot { width: 10px; height: 10px; border-radius: 50%; }
    .amt { font-weight: 650; }
    .pct { text-align: right; color: var(--mat-sys-on-surface-variant); }
    .label { font-size: .75rem; color: var(--mat-sys-on-surface-variant); }
    .value { font-weight: 700; }
    .pos { color: var(--wl-gain); }
    .neg { color: var(--wl-loss); }
    .hint { font-size: .85rem; color: var(--mat-sys-on-surface-variant); }
    .wp-link { margin-top: .75rem; }
    .table-scroll { overflow-x: auto; }
    .rates-table { width: 100%; border-collapse: collapse; font-size: .88rem; }
    .rates-table th, .rates-table td { padding: .45rem .6rem; border-bottom: 1px solid var(--mat-sys-outline-variant); text-align: left; white-space: nowrap; }
    .rates-table th { font-size: .75rem; font-weight: 650; color: var(--mat-sys-on-surface-variant); }
    .num { text-align: right !important; font-variant-numeric: tabular-nums; }
    .strong { font-weight: 750; }
    .inv { font-weight: 650; color: inherit; text-decoration: none; }
    .inv:hover { text-decoration: underline; }
    .inst { margin-left: .4rem; font-size: .75rem; color: var(--mat-sys-on-surface-variant); }
    .stale { font-size: 16px; width: 16px; height: 16px; vertical-align: middle; margin-left: .3rem; color: var(--wl-accent-amber); }
  `,
})
export class WealthPanelsComponent {
  private readonly lang = inject(LanguageService);

  readonly data = input.required<DashboardResponse>();
  readonly plan = input<MonthlyPlanResponse | null>(null);
  readonly snapshots = input<PortfolioSnapshot[]>([]);

  readonly staleDays = STALE_AFTER_DAYS;

  readonly doughnutOptions: ChartConfiguration<'doughnut'>['options'] = {
    responsive: true,
    maintainAspectRatio: false,
    cutout: '62%',
    plugins: {
      legend: { display: false },
      tooltip: { callbacks: { label: ctx => `${ctx.label}: ${formatMoney(Number(ctx.raw), 'BRL', this.lang.lang(), 0)}` } },
    },
  };

  readonly barOptions: ChartConfiguration<'bar'>['options'] = {
    responsive: true,
    maintainAspectRatio: false,
    plugins: {
      legend: { display: false },
      tooltip: {
        callbacks: {
          label: ctx => formatMoney(Number(ctx.raw), 'BRL', this.lang.lang(), 0),
          afterLabel: ctx => this.liquidityNames()[ctx.dataIndex] ?? '',
        },
      },
    },
    scales: {
      y: { beginAtZero: true, grid: { color: 'rgba(148,163,184,0.12)' }, ticks: { callback: v => formatMoney(Number(v), 'BRL', this.lang.lang(), 0) } },
      x: { grid: { display: false } },
    },
  };

  readonly stackedLineOptions: ChartConfiguration<'line'>['options'] = {
    responsive: true,
    maintainAspectRatio: false,
    plugins: {
      legend: { position: 'bottom', labels: { boxWidth: 12, usePointStyle: true } },
      tooltip: { mode: 'index', intersect: false, callbacks: { label: ctx => `${ctx.dataset.label}: ${formatMoney(Number(ctx.raw), 'BRL', this.lang.lang(), 0)}` } },
    },
    interaction: { mode: 'nearest', axis: 'x', intersect: false },
    scales: {
      y: { stacked: true, grid: { color: 'rgba(148,163,184,0.12)' }, ticks: { callback: v => formatMoney(Number(v), 'BRL', this.lang.lang(), 0) } },
      x: { grid: { display: false }, ticks: { maxRotation: 0, autoSkip: true, maxTicksLimit: 8 } },
    },
    elements: { point: { radius: 2, hoverRadius: 4 } },
  };

  color(i: number): string {
    return PALETTE[i % PALETTE.length];
  }

  staleText(days: number): string {
    return this.lang.tf('rates.stale', { n: days });
  }

  readonly planChart = computed<ChartConfiguration<'doughnut'>['data']>(() => {
    const p = this.plan();
    const cats = p?.categories ?? [];
    return {
      labels: cats.map(c => c.category),
      datasets: [{ data: cats.map(c => c.total), backgroundColor: cats.map((_, i) => this.color(i)), borderWidth: 0 }],
    };
  });

  private readonly liquidityNames = computed(() => {
    const l = this.data().liquidity;
    return ['', ...(l.marketBrl > 0 ? [''] : []), ...l.locked.map(b => b.names.join(', '))];
  });

  readonly liquidityChart = computed<ChartConfiguration<'bar'>['data']>(() => {
    this.lang.lang();
    const l = this.data().liquidity;
    const labels = [this.lang.t('liq.now')];
    const values = [l.immediateBrl];
    const colors = ['#14b8a6'];
    if (l.marketBrl > 0) {
      labels.push(this.lang.t('liq.market'));
      values.push(l.marketBrl);
      colors.push('#8b5cf6');
    }
    for (const b of l.locked) {
      labels.push(this.lang.monthLabel(b.year, b.month));
      values.push(b.amountBrl);
      colors.push('#f59e0b');
    }
    return { labels, datasets: [{ data: values, backgroundColor: colors, borderRadius: 6 }] };
  });

  readonly historyChart = computed<ChartConfiguration<'line'>['data']>(() => {
    this.lang.lang();
    const snaps = [...this.snapshots()].sort((a, b) => a.snapshotDate.localeCompare(b.snapshotDate));
    const locale = this.lang.lang() === 'pt' ? 'pt-BR' : 'en-US';
    const labels = snaps.map(s => new Date(s.snapshotDate).toLocaleDateString(locale, { day: '2-digit', month: 'short' }));
    const series = (label: string, color: string, pick: (s: PortfolioSnapshot) => number) => ({
      label,
      data: snaps.map(s => Math.round(pick(s))),
      borderColor: color,
      backgroundColor: color + '33',
      fill: true,
      tension: 0.3,
      borderWidth: 2,
    });
    return {
      labels,
      datasets: [
        series(this.lang.t('hist.cash'), '#14b8a6', s => s.cashAmountBrl),
        series(this.lang.t('hist.fixed'), '#f59e0b', s => s.fixedIncomeAmountBrl),
        series(this.lang.t('hist.variable'), '#8b5cf6', s => s.variableIncomeAmountBrl),
      ],
    };
  });
}
