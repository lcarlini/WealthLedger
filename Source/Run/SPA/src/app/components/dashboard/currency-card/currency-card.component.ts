import { Component, computed, inject, input, signal } from '@angular/core';
import { DatePipe } from '@angular/common';
import { MatCardModule } from '@angular/material/card';
import { MatIconModule } from '@angular/material/icon';
import { MatButtonToggleModule } from '@angular/material/button-toggle';
import { MatTooltipModule } from '@angular/material/tooltip';

import { CurrencyCode, DashboardResponse } from '../../../models/dashboard';
import { MoneyPipe, NumPipe } from '../../../shared/pipes/money.pipe';
import { TranslatePipe } from '../../../shared/i18n/translate.pipe';

const StorageKey = 'wl-dash-total-currency';

const SYMBOL_ICON: Record<CurrencyCode, string> = { BRL: 'payments', USD: 'attach_money', EUR: 'euro' };

/** Money per currency (native amounts) plus the whole portfolio expressed in BRL, USD or EUR. */
@Component({
  selector: 'app-currency-card',
  standalone: true,
  imports: [DatePipe, MatCardModule, MatIconModule, MatButtonToggleModule, MatTooltipModule, MoneyPipe, NumPipe, TranslatePipe],
  template: `
    @let d = data();
    <mat-card class="cur-card">
      <mat-card-header>
        <mat-icon mat-card-avatar class="cur-avatar">currency_exchange</mat-icon>
        <mat-card-title>{{ 'cur.title' | t }}</mat-card-title>
        <mat-card-subtitle>{{ 'cur.sub' | t }}</mat-card-subtitle>
      </mat-card-header>
      <mat-card-content>
        @if (d.fxUnavailable) {
          <div class="cur-warn" role="alert"><mat-icon>warning</mat-icon>{{ 'dash.fxMissing' | t }}</div>
        }

        <div class="cur-share" aria-hidden="true">
          @for (b of d.byCurrency; track b.currency) {
            <span [class]="'seg ' + b.currency" [style.flex-grow]="b.sharePercent || 0.0001"></span>
          }
        </div>

        <div class="cur-grid">
          @for (b of d.byCurrency; track b.currency) {
            <div class="cur-tile" [class]="'cur-tile ' + b.currency">
              <div class="cur-head">
                <mat-icon>{{ icon(b.currency) }}</mat-icon>
                <span class="code">{{ b.currency }}</span>
                <span class="share">{{ b.sharePercent | num:1 }}% {{ 'cur.ofTotal' | t }}</span>
              </div>
              <div class="cur-native">{{ b.nativeAmount | money:b.currency }}</div>
              @if (b.currency !== 'BRL') {
                <div class="cur-brl">
                  @if (b.rate > 0) {
                    ≈ {{ b.amountBrl | money:'BRL' }}
                    <span class="rate" [matTooltip]="d.fxQuoteDate ? ('cur.rate' | t) + ' ' + (d.fxQuoteDate | date:'shortDate') : ''">
                      · 1 {{ b.currency }} = {{ b.rate | money:'BRL':4 }}
                    </span>
                  } @else {
                    <span class="neg">{{ 'cur.noRate' | t }}</span>
                  }
                </div>
              }
              <div class="cur-count">{{ b.count }} {{ 'cur.holdings' | t }}</div>
            </div>
          }

          <div class="cur-tile total">
            <div class="cur-head">
              <mat-icon>account_balance_wallet</mat-icon>
              <span class="code nowrap">{{ 'cur.totalIn' | t }}</span>
              <mat-button-toggle-group hideSingleSelectionIndicator class="cur-toggle"
                                       [value]="totalCurrency()" (change)="setTotalCurrency($event.value)"
                                       [attr.aria-label]="'cur.totalIn' | t">
                <mat-button-toggle value="BRL">R$</mat-button-toggle>
                <mat-button-toggle value="USD" [disabled]="!d.usdBrl">US$</mat-button-toggle>
                <mat-button-toggle value="EUR" [disabled]="!d.eurBrl">€</mat-button-toggle>
              </mat-button-toggle-group>
            </div>
            <div class="cur-native">{{ total() | money:totalCurrency() }}</div>
            <div class="cur-brl">
              @if (totalCurrency() !== 'BRL') { ≈ {{ d.totalAmount | money:'BRL' }} }
              @if (d.fxFromCache) { <span class="badge" [matTooltip]="'dash.fxCached' | t">{{ 'dash.cached' | t }}</span> }
            </div>
            <div class="cur-count">{{ d.investmentCount }} {{ 'cur.holdings' | t }}</div>
          </div>
        </div>
      </mat-card-content>
    </mat-card>
  `,
  styles: `
    .cur-card { margin-bottom: 1rem; }
    .cur-avatar { color: var(--wl-accent-sky); font-size: 32px; width: 40px; height: 40px; display: grid; place-items: center; }
    .cur-warn {
      display: flex; gap: .5rem; align-items: center; padding: .6rem .8rem; margin-bottom: .75rem;
      border-radius: var(--wl-radius); color: var(--wl-loss);
      background: color-mix(in srgb, var(--wl-loss) 12%, transparent);
    }
    .cur-share { display: flex; height: 8px; border-radius: 999px; overflow: hidden; gap: 2px; margin: .25rem 0 1rem; }
    .seg.BRL, .cur-tile.BRL .cur-head mat-icon { background: var(--wl-accent-emerald); }
    .seg.USD, .cur-tile.USD .cur-head mat-icon { background: var(--wl-accent-sky); }
    .seg.EUR, .cur-tile.EUR .cur-head mat-icon { background: var(--wl-accent-purple); }
    .cur-grid { display: grid; grid-template-columns: repeat(auto-fit, minmax(210px, 1fr)); gap: .75rem; }
    .cur-tile {
      padding: .85rem 1rem; border-radius: var(--wl-radius);
      background: var(--mat-sys-surface-container); border: 1px solid var(--mat-sys-outline-variant);
      display: flex; flex-direction: column; gap: .2rem; min-width: 0;
    }
    .cur-tile.total { background: color-mix(in srgb, var(--wl-accent) 10%, var(--mat-sys-surface-container)); }
    .cur-head { display: flex; align-items: center; gap: .5rem; min-height: 32px; }
    .cur-head mat-icon {
      width: 26px; height: 26px; font-size: 18px; line-height: 26px; text-align: center;
      border-radius: 50%; color: #fff; background: var(--wl-accent);
    }
    .code { font-weight: 700; letter-spacing: .03em; }
    .nowrap { white-space: nowrap; }
    .share { margin-left: auto; font-size: .78rem; color: var(--mat-sys-on-surface-variant); }
    .cur-native { font-size: 1.45rem; font-weight: 750; letter-spacing: -.02em; overflow-wrap: anywhere; }
    .cur-brl { font-size: .85rem; color: var(--mat-sys-on-surface-variant); }
    .rate { white-space: nowrap; }
    .cur-count { font-size: .75rem; color: var(--mat-sys-on-surface-variant); }
    .cur-tile.total .cur-head { flex-wrap: wrap; }
    .cur-toggle { margin-left: auto; --mat-standard-button-toggle-height: 28px; font-size: .78rem; flex-shrink: 0; }
    .badge { margin-left: .35rem; font-size: .7rem; padding: 0 .4rem; border-radius: 999px; background: var(--mat-sys-surface-container-high); }
    .neg { color: var(--wl-loss); }
  `,
})
export class CurrencyCardComponent {
  readonly data = input.required<DashboardResponse>();

  readonly totalCurrency = signal<CurrencyCode>(this.readStored());

  readonly total = computed(() => {
    const d = this.data();
    switch (this.totalCurrency()) {
      case 'USD': return d.totalUsd;
      case 'EUR': return d.totalEur;
      default: return d.totalAmount;
    }
  });

  icon(c: CurrencyCode): string {
    return SYMBOL_ICON[c] ?? 'payments';
  }

  setTotalCurrency(c: CurrencyCode): void {
    this.totalCurrency.set(c);
    try {
      localStorage.setItem(StorageKey, c);
    } catch {
      /* storage blocked */
    }
  }

  private readStored(): CurrencyCode {
    try {
      const v = localStorage.getItem(StorageKey);
      if (v === 'USD' || v === 'EUR' || v === 'BRL') return v;
    } catch {
      /* storage blocked */
    }
    return 'BRL';
  }
}
