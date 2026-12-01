using System.Globalization;
using System.IO.Compression;
using System.Text;
using HouseholdApp.Application.Modules.Expenses.Application.Export;
using HouseholdApp.Application.Modules.Expenses.Application.Ports;
using HouseholdApp.Web.Shared.Localization;
using Microsoft.Extensions.Localization;

namespace HouseholdApp.Web.Expenses;

/// <summary>Turns exports into downloads: English throughout, UTF-8 with a byte-order mark so Excel reads accents.</summary>
public static class ExpenseExportFiles
{
    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en");

    /// <summary>Category names as an English reader sees them: defaults in English, renamed ones as named.</summary>
    public static Func<ExpenseCategoryDto, string> EnglishCategoryNames(IStringLocalizer localizer) => category =>
    {
        var previous = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = English;
        try { return localizer.CategoryName(category); }
        finally { CultureInfo.CurrentUICulture = previous; }
    };

    public static byte[] Bytes(string csv) => Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(csv)).ToArray();

    /// <summary>One Splitwise CSV per group, named after it, plus the running commitments.</summary>
    public static byte[] Zip(IReadOnlyList<GroupExport> groups, IReadOnlyList<CommitmentExportRow> commitments)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            var taken = new HashSet<string> { "commitments" };
            foreach (var group in groups)
                Add(zip, SplitwiseCsvWriter.FileName(group.GroupName, taken), SplitwiseCsvWriter.Write(group));
            Add(zip, "commitments.csv", CommitmentsCsvWriter.Write(commitments));
        }
        return stream.ToArray();
    }

    private static void Add(ZipArchive zip, string name, string csv)
    {
        using var entry = zip.CreateEntry(name, CompressionLevel.Optimal).Open();
        entry.Write(Bytes(csv));
    }
}
