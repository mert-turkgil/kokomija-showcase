using Kokomija.Data;
using Kokomija.Data.Abstract;
using Kokomija.Data.Concrete;
using Kokomija.Entity;
using Kokomija.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Kokomija.Tests;

/// <summary>Texts changed in Admin → Translations live in the database (WordingOverrides), where a deploy can't undo them.</summary>
public sealed class WordingOverridesTests : IDisposable
{
    private readonly ServiceProvider _services;
    private readonly WordingOverrides _words;

    public WordingOverridesTests()
    {
        var collection = new ServiceCollection();
        collection.AddLogging();
        var dbName = Guid.NewGuid().ToString();
        collection.AddDbContext<ApplicationDbContext>(o => o
            .UseInMemoryDatabase(dbName)
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)));
        collection.AddIdentityCore<ApplicationUser>().AddRoles<IdentityRole>().AddEntityFrameworkStores<ApplicationDbContext>();
        collection.AddScoped<IUnitOfWork, UnitOfWork>();
        _services = collection.BuildServiceProvider();
        _words = new WordingOverrides(_services.GetRequiredService<IServiceScopeFactory>(), NullLogger<WordingOverrides>.Instance);
    }

    public void Dispose() => _services.Dispose();

    [Fact]
    public async Task A_change_is_found_in_its_language_until_it_is_taken_back()
    {
        Assert.Null(_words.Find("SharedResources", "pl-PL", "Nav_Sale"));

        await _words.SetAsync("SharedResources", "Nav_Sale", "pl-PL", "Wyprzedaż", "ola");
        await _words.SetAsync("SharedResources", "Nav_Sale", "pl-PL", "Wyprzedaż!", "ola");   // changed again: one row
        Assert.Equal("Wyprzedaż!", _words.Find("SharedResources", "pl-PL", "Nav_Sale"));
        Assert.Null(_words.Find("SharedResources", "en-US", "Nav_Sale"));
        Assert.Null(_words.Find("CommonResources", "pl-PL", "Nav_Sale"));
        Assert.Contains("Nav_Sale", _words.ChangedKeys("SharedResources"));

        using (var scope = _services.CreateScope())
            Assert.Single(await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().WordingOverrides.ToListAsync());

        await _words.RemoveAsync("SharedResources", "Nav_Sale");
        Assert.Null(_words.Find("SharedResources", "pl-PL", "Nav_Sale"));
        Assert.Empty(_words.ChangedKeys("SharedResources"));
    }

    [Theory]
    [InlineData("Shared", "SharedResources")]
    [InlineData("Home", "CommonResources")]
    [InlineData("Footer", "FooterResources")]
    [InlineData("Cart", "CartResources")]
    [InlineData("Unknown", "SharedResources")]
    public void The_shop_s_short_names_point_at_the_panel_s_files(string resourceName, string file) =>
        Assert.Equal(file, WordingOverrides.FileOf(resourceName));
}
