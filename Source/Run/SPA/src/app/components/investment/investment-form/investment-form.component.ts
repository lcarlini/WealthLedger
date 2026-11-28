import { Component, inject, signal, OnInit, DestroyRef } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router } from '@angular/router';
import { FormBuilder, FormGroup, ReactiveFormsModule, Validators } from '@angular/forms';

import { MatButtonModule } from '@angular/material/button';
import { MatIconModule } from '@angular/material/icon';
import { MatInputModule } from '@angular/material/input';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatCardModule } from '@angular/material/card';
import { MatSnackBar, MatSnackBarModule } from '@angular/material/snack-bar';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatSelectModule } from '@angular/material/select';
import { MatDatepickerModule } from '@angular/material/datepicker';
import { MatNativeDateModule } from '@angular/material/core';
import { MatSlideToggleModule } from '@angular/material/slide-toggle';

import { FinancialInstitution } from '../../../models/financial-institution';
import {
  AccountType,
  AccountTypeLabels,
  Currency,
  CurrencyLabels,
  isFixedTerm,
  isVariableIncome,
} from '../../../models/investment';
import { InvestmentService } from '../../../shared/services/investment.service';
import { FinancialInstitutionService } from '../../../shared/services/financial-institution.service';
import { MatTooltipModule } from '@angular/material/tooltip';
import { PageHeaderComponent } from '../../../shared/components/page-header/page-header.component';

@Component({
  selector: 'app-investment-form',
  standalone: true,
  imports: [
    ReactiveFormsModule,
    MatButtonModule, MatIconModule, MatInputModule, MatFormFieldModule,
    MatCardModule, MatSnackBarModule, MatProgressSpinnerModule,
    MatSelectModule, MatDatepickerModule, MatNativeDateModule,
    MatSlideToggleModule, MatTooltipModule, PageHeaderComponent,
  ],
  templateUrl: './investment-form.component.html',
  styleUrl: './investment-form.component.scss',
})
export class InvestmentFormComponent implements OnInit {
  private readonly destroyRef = inject(DestroyRef);
  private readonly fb = inject(FormBuilder);
  private readonly service = inject(InvestmentService);
  private readonly institutionService = inject(FinancialInstitutionService);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly snackBar = inject(MatSnackBar);

  form!: FormGroup;
  isEdit = signal(false);
  loading = signal(false);
  saving = signal(false);
  entityId = signal<string | null>(null);
  institutions = signal<FinancialInstitution[]>([]);
  isFixedTermType = signal(false);
  isVariableIncomeType = signal(false);
  showMonthlyMovement = signal(false);
  isForeignCurrency = signal(false);

  accountTypes = [
    { value: AccountType.CheckingAccount, label: AccountTypeLabels[AccountType.CheckingAccount], group: 'Cash / Fixed income' },
    { value: AccountType.SavingsBox, label: AccountTypeLabels[AccountType.SavingsBox], group: 'Cash / Fixed income' },
    { value: AccountType.FixedTerm, label: AccountTypeLabels[AccountType.FixedTerm], group: 'Cash / Fixed income' },
    { value: AccountType.Stock, label: AccountTypeLabels[AccountType.Stock], group: 'Variable income' },
    { value: AccountType.FII, label: AccountTypeLabels[AccountType.FII], group: 'Variable income' },
    { value: AccountType.ETF, label: AccountTypeLabels[AccountType.ETF], group: 'Variable income' },
    { value: AccountType.InvestmentFund, label: AccountTypeLabels[AccountType.InvestmentFund], group: 'Variable income' },
    { value: AccountType.BDR, label: AccountTypeLabels[AccountType.BDR], group: 'Variable income' },
    { value: AccountType.Crypto, label: AccountTypeLabels[AccountType.Crypto], group: 'Variable income' },
  ];

  currencies = [
    { value: Currency.BRL, label: CurrencyLabels[Currency.BRL] },
    { value: Currency.USD, label: CurrencyLabels[Currency.USD] },
    { value: Currency.EUR, label: CurrencyLabels[Currency.EUR] },
  ];

  ngOnInit(): void {
    this.form = this.fb.group({
      financialInstitutionId: ['', Validators.required],
      name: ['', [Validators.required, Validators.maxLength(200)]],
      accountType: [AccountType.CheckingAccount, Validators.required],
      currency: [Currency.BRL, Validators.required],
      amount: [0, [Validators.required, Validators.min(0)]],
      principalAmount: [null as number | null, Validators.min(0)],
      startDate: [new Date(), Validators.required],
      cdiPercentage: [100, [Validators.required, Validators.min(0)]],
      annualRatePercent: [null as number | null],
      maturityDate: [null],
      requiresMonthlyMovement: [false],
      monthlyMovementAmount: [null],
      ticker: ['', Validators.maxLength(30)],
      quantity: [null as number | null, Validators.min(0)],
      averagePrice: [null as number | null, Validators.min(0)],
      isIncomeTaxExempt: [false],
    });

    this.form.get('accountType')!.valueChanges.pipe(takeUntilDestroyed(this.destroyRef)).subscribe((type: AccountType) => {
      this.applyAccountTypeRules(type);
    });

    this.form.get('currency')!.valueChanges.pipe(takeUntilDestroyed(this.destroyRef)).subscribe((c: Currency) => {
      this.isForeignCurrency.set(c === Currency.USD || c === Currency.EUR);
      this.applyRateValidators();
    });

    this.form.get('requiresMonthlyMovement')!.valueChanges.pipe(takeUntilDestroyed(this.destroyRef)).subscribe((val: boolean) => {
      this.showMonthlyMovement.set(val);
      if (!val) this.form.get('monthlyMovementAmount')!.setValue(null);
    });

    this.loadInstitutions();

    const id = this.route.snapshot.paramMap.get('id');
    if (id) {
      this.isEdit.set(true);
      this.entityId.set(id);
      this.loadEntity(id);
    }
  }

  async loadInstitutions(): Promise<void> {
    this.institutions.set(await this.institutionService.getAll());
  }

  async loadEntity(id: string): Promise<void> {
    this.loading.set(true);
    try {
      const entity = await this.service.getById(id);
      this.form.patchValue({
        financialInstitutionId: entity.financialInstitutionId,
        name: entity.name,
        accountType: entity.accountType,
        currency: entity.currency ?? Currency.BRL,
        amount: entity.amount,
        principalAmount: entity.principalAmount ?? entity.amount,
        startDate: entity.startDate ? new Date(entity.startDate) : new Date(entity.createdDate),
        cdiPercentage: entity.cdiPercentage,
        annualRatePercent: entity.annualRatePercent ?? null,
        maturityDate: entity.maturityDate ? new Date(entity.maturityDate) : null,
        requiresMonthlyMovement: entity.requiresMonthlyMovement,
        monthlyMovementAmount: entity.monthlyMovementAmount,
        ticker: entity.ticker ?? '',
        quantity: entity.quantity ?? null,
        averagePrice: entity.averagePrice ?? null,
        isIncomeTaxExempt: entity.isIncomeTaxExempt ?? false,
      });
      this.applyAccountTypeRules(entity.accountType);
      this.showMonthlyMovement.set(entity.requiresMonthlyMovement);
      this.isForeignCurrency.set(entity.currency === Currency.USD || entity.currency === Currency.EUR);
    } catch {
      this.snackBar.open('Failed to load investment.', 'Close', { duration: 3000 });
      this.router.navigate(['/investments']);
    } finally {
      this.loading.set(false);
    }
  }

  async onSubmit(): Promise<void> {
    if (this.form.invalid) {
      this.form.markAllAsTouched();
      return;
    }

    this.saving.set(true);
    try {
      const body = { ...this.form.value };
      if (body.maturityDate instanceof Date) {
        body.maturityDate = body.maturityDate.toISOString();
      }
      if (body.startDate instanceof Date) {
        body.startDate = body.startDate.toISOString();
      }
      if (body.principalAmount == null || body.principalAmount === '') {
        body.principalAmount = body.amount;
      }

      if (isVariableIncome(body.accountType)) {
        body.maturityDate = null;
        body.requiresMonthlyMovement = false;
        body.monthlyMovementAmount = null;
        body.cdiPercentage = 0;
        body.annualRatePercent = body.currency === Currency.BRL ? null : 0;
        body.ticker = body.ticker?.trim() || null;
        body.isIncomeTaxExempt = false;
      } else {
        body.ticker = null;
        body.quantity = null;
        body.averagePrice = null;
        if (body.accountType === AccountType.SavingsBox) {
          body.isIncomeTaxExempt = true;
        }
      }

      if (this.isEdit() && this.entityId()) {
        await this.service.update(this.entityId()!, body);
        this.snackBar.open('Investment updated.', 'Close', { duration: 3000 });
        this.router.navigate(['/investments', this.entityId()]);
      } else {
        const created = await this.service.create(body);
        this.snackBar.open('Investment created.', 'Close', { duration: 3000 });
        this.router.navigate(['/investments', created.id]);
      }
    } catch {
      this.snackBar.open('Failed to save investment.', 'Close', { duration: 3000 });
    } finally {
      this.saving.set(false);
    }
  }

  onCancel(): void {
    this.router.navigate(['/investments']);
  }

  private applyAccountTypeRules(type: AccountType): void {
    this.isFixedTermType.set(isFixedTerm(type));
    this.isVariableIncomeType.set(isVariableIncome(type));

    if (isFixedTerm(type)) {
      this.form.get('requiresMonthlyMovement')!.setValue(false);
      this.showMonthlyMovement.set(false);
    }

    if (isVariableIncome(type)) {
      this.form.get('requiresMonthlyMovement')!.setValue(false);
      this.showMonthlyMovement.set(false);
      this.form.get('maturityDate')!.setValue(null);
      this.form.get('cdiPercentage')!.setValue(0);
      if (this.form.get('currency')!.value !== Currency.BRL) {
        this.form.get('annualRatePercent')!.setValue(0);
      } else {
        this.form.get('annualRatePercent')!.setValue(null);
      }
    }

    this.applyRateValidators();
  }

  private applyRateValidators(): void {
    const currency = this.form.get('currency')!.value as Currency;
    const variable = isVariableIncome(this.form.get('accountType')!.value);

    if (variable) {
      this.form.get('cdiPercentage')!.clearValidators();
      this.form.get('cdiPercentage')!.setValidators([Validators.min(0)]);
      this.form.get('annualRatePercent')!.clearValidators();
      this.form.get('annualRatePercent')!.setValidators([Validators.min(0)]);
    } else if (currency === Currency.BRL) {
      this.form.get('cdiPercentage')!.setValidators([Validators.required, Validators.min(0)]);
      this.form.get('annualRatePercent')!.clearValidators();
      this.form.get('annualRatePercent')!.setValue(null);
    } else {
      this.form.get('cdiPercentage')!.clearValidators();
      this.form.get('cdiPercentage')!.setValue(0);
      this.form.get('annualRatePercent')!.setValidators([Validators.required, Validators.min(0)]);
    }

    this.form.get('cdiPercentage')!.updateValueAndValidity({ emitEvent: false });
    this.form.get('annualRatePercent')!.updateValueAndValidity({ emitEvent: false });
  }
}
