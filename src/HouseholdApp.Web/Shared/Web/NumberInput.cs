using System.Globalization;

namespace HouseholdApp.Web.Shared.Web;

public static class NumberInput
{
    /// <summary>Value attribute for a number input: invariant "0.00", empty when not positive.</summary>
    public static string Value(decimal amount) =>
        amount > 0 ? amount.ToString("0.00", CultureInfo.InvariantCulture) : "";

    /// <summary>Value attribute for a money input (money-input.js): current-culture "1.234,56", empty when not positive.</summary>
    public static string Money(decimal amount) =>
        amount > 0 ? amount.ToString("N2", CultureInfo.CurrentCulture) : "";
}
