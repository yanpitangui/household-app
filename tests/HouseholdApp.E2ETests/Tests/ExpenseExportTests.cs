using System.IO.Compression;
using System.Text;
using HouseholdApp.E2ETests.Infrastructure;

namespace HouseholdApp.E2ETests.Tests;

[ClassDataSource<PlaywrightFixture>(Shared = SharedType.PerClass)]
public class ExpenseExportTests(PlaywrightFixture pw)
{
    [Test]
    public async Task Export_all_downloads_one_splitwise_csv_per_group_and_the_commitments()
    {
        await using var ctx = await pw.NewAuthenticatedContextAsync();
        var householdId = await pw.CreateHouseholdAsync(ctx, $"Exp HH {Guid.NewGuid().ToString("N")[..8]}");
        await using var partnerCtx = await pw.AddPartnerAsync(ctx, householdId);
        var page = await ctx.NewTrackedPageAsync();
        var groupId = await page.CreateGroupAsync(pw.AppUrl, householdId, "Trip: Chile");
        await page.RecordEqualSplitAsync(pw.AppUrl, householdId, groupId, "Hotel", "300");

        await page.GotoAsync($"{pw.AppUrl}/h/{householdId}/expenses");
        var download = await page.RunAndWaitForDownloadAsync(() => page.ClickAsync("#export-all-link"));
        // The download stream reads asynchronously only; ZipArchive needs a seekable copy.
        using var bytes = new MemoryStream();
        await using (var stream = await download.CreateReadStreamAsync())
            await stream.CopyToAsync(bytes);
        bytes.Position = 0;
        using var zip = new ZipArchive(bytes);

        var names = zip.Entries.Select(e => e.FullName).ToList();
        await Assert.That(names).Contains("Trip- Chile.csv");
        await Assert.That(names).Contains("commitments.csv");

        using var reader = new StreamReader(zip.GetEntry("Trip- Chile.csv")!.Open(), Encoding.UTF8);
        var csv = await reader.ReadToEndAsync();
        await Assert.That(csv).Contains("Date,Description,Category,Cost,Currency,");
        await Assert.That(csv).Contains(",Hotel,,300.00,BRL,");
        await Assert.That(csv).Contains("Total balance");
    }
}
