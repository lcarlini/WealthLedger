import { Pipe, PipeTransform, inject } from '@angular/core';
import { LanguageService } from '../i18n/language.service';

const formatters = new Map<string, Intl.NumberFormat>();

/** Formats money for the current language: R$ 1.234,56 in Portuguese, R$1,234.56 in English. */
export function formatMoney(
  value: number | null | undefined,
  currency = 'BRL',
  lang: 'pt' | 'en' = 'pt',
  digits = 2,
): string {
  if (value == null || !Number.isFinite(value)) return '—';
  const locale = lang === 'pt' ? 'pt-BR' : 'en-US';
  const key = `${locale}|${currency}|${digits}`;
  let f = formatters.get(key);
  if (!f) {
    f = new Intl.NumberFormat(locale, {
      style: 'currency',
      currency,
      minimumFractionDigits: digits,
      maximumFractionDigits: digits,
    });
    formatters.set(key, f);
  }
  return f.format(value);
}

/** Plain number in the current language (1.234,56 / 1,234.56). */
export function formatNumber(value: number | null | undefined, lang: 'pt' | 'en' = 'pt', digits = 2): string {
  if (value == null || !Number.isFinite(value)) return '—';
  return value.toLocaleString(lang === 'pt' ? 'pt-BR' : 'en-US', {
    minimumFractionDigits: digits,
    maximumFractionDigits: digits,
  });
}

/** `{{ value | money }}`, `{{ value | money:'USD' }}`, `{{ value | money:'BRL':0 }}` */
@Pipe({ name: 'money', standalone: true, pure: false })
export class MoneyPipe implements PipeTransform {
  private readonly lang = inject(LanguageService);

  transform(value: number | null | undefined, currency = 'BRL', digits = 2): string {
    return formatMoney(value, currency || 'BRL', this.lang.lang(), digits);
  }
}

/** `{{ value | num }}`, `{{ value | num:1 }}` */
@Pipe({ name: 'num', standalone: true, pure: false })
export class NumPipe implements PipeTransform {
  private readonly lang = inject(LanguageService);

  transform(value: number | null | undefined, digits = 2): string {
    return formatNumber(value, this.lang.lang(), digits);
  }
}
