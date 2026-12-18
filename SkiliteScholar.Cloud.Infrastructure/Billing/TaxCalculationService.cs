using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SkiliteScholar.Cloud.Application.Billing;
using SkiliteScholar.Cloud.Domain.Billing;
using SkiliteScholar.Cloud.Infrastructure.Persistence;

namespace SkiliteScholar.Cloud.Infrastructure.Billing;

/// <summary>
/// Effective-dated, deterministic integer-pesewa tax and charge calculator.
/// Clearly distinguishes statutory government taxes (e.g. VAT, NHIL, GETFund) from fixed platform service charges,
/// and supports TaxExclusive, TaxInclusive, and TaxExempt pricing modes.
/// </summary>
public sealed class TaxCalculationService(
    CloudDbContext db,
    IOptions<PaystackOptions> options) : ITaxCalculationService
{
    public async Task<TaxQuoteDto> CalculateAsync(
        long basePricePesewas,
        string currency,
        DateTime asOfUtc,
        TaxPricingMode? modeOverride = null,
        CancellationToken cancellationToken = default)
    {
        if (basePricePesewas < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(basePricePesewas), "Base price cannot be negative.");
        }

        var opts = options.Value;
        var effectiveMode = modeOverride ?? opts.DefaultTaxMode;

        if (basePricePesewas == 0 || effectiveMode == TaxPricingMode.TaxExempt)
        {
            return new TaxQuoteDto(
                currency,
                TaxPricingMode.TaxExempt,
                basePricePesewas,
                0,
                basePricePesewas,
                [],
                "Tax-exempt or zero-value transaction. No tax applied.");
        }

        var activeRules = await db.TaxRuleDefinitions
            .AsNoTracking()
            .Where(r => r.IsActive && r.EffectiveFromUtc <= asOfUtc && (r.EffectiveToUtc == null || r.EffectiveToUtc >= asOfUtc))
            .OrderBy(r => r.DisplayOrder)
            .ThenBy(r => r.Code)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        if (activeRules.Count == 0)
        {
            return new TaxQuoteDto(
                currency,
                TaxPricingMode.TaxExempt,
                basePricePesewas,
                0,
                basePricePesewas,
                [],
                "No active tax rules configured for this effective date.");
        }

        var lines = new List<TaxLineDto>();

        if (effectiveMode == TaxPricingMode.TaxExclusive)
        {
            long totalTaxAndCharges = 0;
            foreach (var rule in activeRules)
            {
                var pctAmount = rule.RatePercent > 0m
                    ? (long)Math.Round(basePricePesewas * (rule.RatePercent / 100m), 0, MidpointRounding.AwayFromZero)
                    : 0L;
                var lineAmount = pctAmount + rule.FixedServiceChargePesewas;
                totalTaxAndCharges += lineAmount;
                lines.Add(new TaxLineDto(rule.Code, rule.Name, rule.RatePercent, rule.FixedServiceChargePesewas, lineAmount, rule.IsGovernmentTax));
            }

            return new TaxQuoteDto(
                currency,
                TaxPricingMode.TaxExclusive,
                basePricePesewas,
                totalTaxAndCharges,
                basePricePesewas + totalTaxAndCharges,
                lines,
                "Tax-exclusive quote. Statutory taxes are shown separately from any platform service charges.");
        }
        else
        {
            // TaxInclusive: basePricePesewas is the total payable; extract net base + tax components deterministically.
            var totalFixed = activeRules.Sum(r => r.FixedServiceChargePesewas);
            var taxableGross = Math.Max(0, basePricePesewas - totalFixed);
            var totalRatePercent = activeRules.Sum(r => r.RatePercent);
            var divisor = 1m + (totalRatePercent / 100m);
            var netBase = divisor > 0m
                ? (long)Math.Round(taxableGross / divisor, 0, MidpointRounding.AwayFromZero)
                : taxableGross;

            long totalExtracted = 0;
            foreach (var rule in activeRules)
            {
                var pctAmount = rule.RatePercent > 0m
                    ? (long)Math.Round(netBase * (rule.RatePercent / 100m), 0, MidpointRounding.AwayFromZero)
                    : 0L;
                var lineAmount = pctAmount + rule.FixedServiceChargePesewas;
                totalExtracted += lineAmount;
                lines.Add(new TaxLineDto(rule.Code, rule.Name, rule.RatePercent, rule.FixedServiceChargePesewas, lineAmount, rule.IsGovernmentTax));
            }

            // Reconcile 1-pesewa rounding drift into netBase so netBase + totalExtracted == basePricePesewas exactly.
            var adjustedNetBase = Math.Max(0, basePricePesewas - totalExtracted);

            return new TaxQuoteDto(
                currency,
                TaxPricingMode.TaxInclusive,
                adjustedNetBase,
                totalExtracted,
                basePricePesewas,
                lines,
                "Tax-inclusive quote. Taxes extracted from total payable with deterministic integer-pesewa rounding.");
        }
    }
}
