using System.Security.Claims;
using AF0E.DB;
using AF0E.DB.Models;
using Logbook.Api.Handlers;
using Logbook.Api.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace AF0E.LogbookApi.UnitTests;

public sealed class LogbookVisibilityTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task GetLogFiltersIncompleteRecordsBeforeCountingAndPaging(bool authenticated, bool isAdmin)
    {
        using var db = new TestDbContext();
        await db.Database.OpenConnectionAsync();
        await db.Database.EnsureCreatedAsync();
        var date = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        db.Log.AddRange(
            CreateLog(1, date.AddMinutes(4), "N"),
            CreateLog(2, date.AddMinutes(3), "Y"),
            CreateLog(3, date.AddMinutes(2), "N"),
            CreateLog(4, date.AddMinutes(1), null),
            CreateLog(5, date, ""));
        await db.SaveChangesAsync();
        var httpContext = new HttpContextAccessor
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(authenticated ? new ClaimsIdentity("Test") : new ClaimsIdentity())
            }
        };
        var authorization = new TestAuthorizationService(isAdmin);

        var result = await LogbookHandlers.GetLog(
            null, 1, 2, null, null, null, null, db, authorization, httpContext);

        Assert.Equal(isAdmin ? 5 : 3, result.TotalCount);
        int[] expectedIds = isAdmin ? [2, 3] : [4, 5];
        Assert.Equal(expectedIds, result.Contacts.Select(x => x.Id).ToArray());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetLogPreservesCallAndDateFilters(bool isAdmin)
    {
        using var db = new TestDbContext();
        await db.Database.OpenConnectionAsync();
        await db.Database.EnsureCreatedAsync();
        var date = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        db.Log.AddRange(
            CreateLog(1, date, "N"),
            CreateLog(2, date, "Y"),
            CreateLog(3, date.AddDays(-1), "Y"),
            new HrdLog { ColPrimaryKey = 4, ColCall = "W1AW", ColTimeOn = date });
        await db.SaveChangesAsync();
        var httpContext = new HttpContextAccessor { HttpContext = new DefaultHttpContext() };

        var result = await LogbookHandlers.GetLog(
            "AF0E", null, null, null, null, "2026-12-01", "2026-12-01",
            db, new TestAuthorizationService(isAdmin), httpContext);

        Assert.Equal(isAdmin ? 2 : 1, result.TotalCount);
        int[] expectedIds = isAdmin ? [1, 2] : [2];
        Assert.Equal(expectedIds, result.Contacts.Select(x => x.Id).Order().ToArray());
    }

    [Fact]
    public async Task GetAdifIncludesOnlyCompletedRecords()
    {
        using var db = new TestDbContext();
        await db.Database.OpenConnectionAsync();
        await db.Database.EnsureCreatedAsync();
        var date = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        db.Log.AddRange(
            CreateLog(1, date.AddMinutes(3), "N"),
            CreateLog(2, date.AddMinutes(2), "Y"),
            CreateLog(3, date.AddMinutes(1), null),
            CreateLog(4, date, ""),
            CreateLog(5, date.AddMinutes(4), "I"),
            CreateLog(6, date.AddMinutes(5), "Y"));
        await db.SaveChangesAsync();

        var result = await LogbookHandlers.GetAdif(null, null, null, db);

        DateTime[] expectedDates = [date.AddMinutes(5), date.AddMinutes(2)];
        Assert.Equal(expectedDates, result.Select(x => x.Date).ToArray());
    }

    [Fact]
    public async Task GetAdifPreservesCallDateAndRequiredFieldFilters()
    {
        using var db = new TestDbContext();
        await db.Database.OpenConnectionAsync();
        await db.Database.EnsureCreatedAsync();
        var date = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var differentCall = CreateLog(4, date, "Y");
        differentCall.ColCall = "W1AW";
        var missingDate = CreateLog(5, date, "Y");
        missingDate.ColTimeOn = null;
        var missingBand = CreateLog(6, date, "Y");
        missingBand.ColBand = null;
        var missingMode = CreateLog(7, date, "Y");
        missingMode.ColMode = null;
        db.Log.AddRange(
            CreateLog(1, date.AddMinutes(1), "N"),
            CreateLog(2, date, "Y"),
            CreateLog(3, date.AddDays(-1), "Y"),
            differentCall, missingDate, missingBand, missingMode);
        await db.SaveChangesAsync();
        var result = await LogbookHandlers.GetAdif(
            "AF0E", "2026-12-01", "2026-12-01", db);

        DateTime[] expectedDates = [date];
        Assert.Equal(expectedDates, result.Select(x => x.Date).ToArray());
    }

    private static HrdLog CreateLog(int id, DateTime date, string? complete) => new()
    {
        ColPrimaryKey = id,
        ColCall = "AF0E",
        ColTimeOn = date,
        ColBand = "20m",
        ColMode = "CW",
        ColQsoComplete = complete
    };

    private sealed class TestDbContext() : HrdDbContext(string.Empty)
    {
        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseSqlite("Data Source=:memory:")
                .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking);

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.Entity<PotaPark>().Ignore(x => x.GeoPoint);
        }
    }

    private sealed class TestAuthorizationService(bool isAdmin) : IAuthorizationService
    {
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user, object? resource, string policyName)
        {
            Assert.Equal(Policies.AdminOnly, policyName);
            return Task.FromResult(isAdmin ? AuthorizationResult.Success() : AuthorizationResult.Failed());
        }

        public Task<AuthorizationResult> AuthorizeAsync(
            ClaimsPrincipal user, object? resource, IEnumerable<IAuthorizationRequirement> requirements)
            => throw new InvalidOperationException("Expected authorization by policy name.");
    }
}
