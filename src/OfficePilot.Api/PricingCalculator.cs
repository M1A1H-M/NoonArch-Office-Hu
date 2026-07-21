namespace OfficePilot;

public static class PricingCalculator
{
    public static PricingSnapshot Calculate(ProjectIntake intake, PricingConfiguration pricing) => Calculate(
        intake.LandAreaSquareMeters,
        intake.BasementFloors,
        intake.GroundFloors,
        intake.NonTypicalFloors,
        intake.TypicalFloors,
        pricing);

    public static PricingSnapshot Calculate(
        decimal landAreaSquareMeters,
        int basementFloors,
        int groundFloors,
        int nonTypicalFloors,
        int typicalFloors,
        PricingConfiguration pricing)
    {
        var area = Math.Max(0, landAreaSquareMeters);
        var basement = Math.Max(0, basementFloors);
        var ground = Math.Max(0, groundFloors);
        var nonTypical = Math.Max(0, nonTypicalFloors);
        var typical = Math.Max(0, typicalFloors);
        var basementPrice = Money(area * basement * Math.Max(0, pricing.BasementRatePerSquareMeter));
        var groundPrice = Money(area * ground * Math.Max(0, pricing.GroundRatePerSquareMeter));
        var nonTypicalPrice = Money(area * nonTypical * Math.Max(0, pricing.NonTypicalRatePerSquareMeter));
        var typicalPrice = Money(area * typical * Math.Max(0, pricing.TypicalRatePerSquareMeter));
        var subtotal = Money(basementPrice + groundPrice + nonTypicalPrice + typicalPrice);
        var vatPercent = Math.Clamp(pricing.VatPercent, 0, 100);
        var vat = Money(subtotal * vatPercent / 100m);
        return new PricingSnapshot
        {
            Currency = string.IsNullOrWhiteSpace(pricing.Currency) ? "SAR" : pricing.Currency.Trim().ToUpperInvariant(),
            LandAreaSquareMeters = area,
            BasementRatePerSquareMeter = Math.Max(0, pricing.BasementRatePerSquareMeter),
            GroundRatePerSquareMeter = Math.Max(0, pricing.GroundRatePerSquareMeter),
            NonTypicalRatePerSquareMeter = Math.Max(0, pricing.NonTypicalRatePerSquareMeter),
            TypicalRatePerSquareMeter = Math.Max(0, pricing.TypicalRatePerSquareMeter),
            BasementPrice = basementPrice,
            GroundPrice = groundPrice,
            NonTypicalPrice = nonTypicalPrice,
            TypicalPrice = typicalPrice,
            Subtotal = subtotal,
            VatPercent = vatPercent,
            VatAmount = vat,
            Total = Money(subtotal + vat),
            TotalFloors = basement + ground + nonTypical + typical,
            CalculatedAt = DateTimeOffset.UtcNow
        };
    }

    private static decimal Money(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);
}
