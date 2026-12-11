#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

namespace SignalRMapRealtime.Tests.BackgroundJobs;

using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using SignalRMapRealtime.BackgroundJobs;
using SignalRMapRealtime.Data;
using SignalRMapRealtime.Domain.Enums;
using SignalRMapRealtime.Domain.Models;
using Xunit;

/// <summary>
/// Tests for <see cref="SessionCleanupWorker"/> against a real SQLite engine (in-memory, shared open connection).
/// The EF Core InMemory provider does not support ExecuteUpdate/ExecuteDelete, so it cannot be used here.
/// </summary>
public sealed class SessionCleanupWorkerTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _services;

    public SessionCleanupWorkerTests()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        var services = new ServiceCollection();
        services.AddDbContext<ApplicationDbContext>(options => options
            .UseSqlite(_connection)
            .ReplaceService<IModelCustomizer, SqliteModelCustomizer>());
        _services = services.BuildServiceProvider();

        using var scope = _services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Database.EnsureCreated();
    }

    public void Dispose()
    {
        _services.Dispose();
        _connection.Dispose();
    }

    [Fact]
    public async Task CleanupInactiveSessionsAsync_ActiveSessionIdleOver24Hours_BecomesCompletedAndUpdatedAtRefreshed()
    {
        var staleUpdatedAt = DateTime.UtcNow.AddHours(-25);
        int sessionId;
        using (var seed = _services.CreateScope())
        {
            var context = seed.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var vehicleId = await SeedVehicleAsync(context);
            sessionId = await SeedSessionAsync(context, vehicleId, SessionStatus.Active, staleUpdatedAt);
        }

        var before = DateTime.UtcNow;
        using (var scope = _services.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await CreateWorker(archiveBatchSize: 5000).CleanupInactiveSessionsAsync(context, CancellationToken.None);
        }

        using var verifyScope = _services.CreateScope();
        var verify = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var session = await verify.TrackingSessions.AsNoTracking().SingleAsync(s => s.Id == sessionId);
        session.Status.Should().Be(SessionStatus.Completed);
        session.UpdatedAt.Should().BeOnOrAfter(before.AddSeconds(-1));
        session.UpdatedAt.Should().BeAfter(staleUpdatedAt);
    }

    [Fact]
    public async Task CleanupInactiveSessionsAsync_RecentActiveAndOldCompletedSessions_AreUntouched()
    {
        var recentUpdatedAt = DateTime.UtcNow.AddHours(-1);
        var oldUpdatedAt = DateTime.UtcNow.AddDays(-10);
        int recentActiveId;
        int oldCompletedId;
        using (var seed = _services.CreateScope())
        {
            var context = seed.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var vehicleId = await SeedVehicleAsync(context);
            recentActiveId = await SeedSessionAsync(context, vehicleId, SessionStatus.Active, recentUpdatedAt);
            oldCompletedId = await SeedSessionAsync(context, vehicleId, SessionStatus.Completed, oldUpdatedAt);
        }

        using (var scope = _services.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await CreateWorker(archiveBatchSize: 5000).CleanupInactiveSessionsAsync(context, CancellationToken.None);
        }

        using var verifyScope = _services.CreateScope();
        var verify = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var recent = await verify.TrackingSessions.AsNoTracking().SingleAsync(s => s.Id == recentActiveId);
        var old = await verify.TrackingSessions.AsNoTracking().SingleAsync(s => s.Id == oldCompletedId);

        recent.Status.Should().Be(SessionStatus.Active);
        recent.UpdatedAt.Should().BeCloseTo(recentUpdatedAt, TimeSpan.FromSeconds(1));
        old.Status.Should().Be(SessionStatus.Completed);
        old.UpdatedAt.Should().BeCloseTo(oldUpdatedAt, TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task ArchiveOldLocationsAsync_LocationsOlderThan30Days_AreDeletedAndNewerKept()
    {
        int oldLocationId;
        int newLocationId;
        using (var seed = _services.CreateScope())
        {
            var context = seed.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var vehicleId = await SeedVehicleAsync(context);
            var sessionId = await SeedSessionAsync(context, vehicleId, SessionStatus.Active, DateTime.UtcNow);
            oldLocationId = await SeedLocationAsync(context, vehicleId, sessionId, DateTime.UtcNow.AddDays(-31));
            newLocationId = await SeedLocationAsync(context, vehicleId, sessionId, DateTime.UtcNow.AddDays(-29));
        }

        using (var scope = _services.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await CreateWorker(archiveBatchSize: 5000).ArchiveOldLocationsAsync(context, CancellationToken.None);
        }

        using var verifyScope = _services.CreateScope();
        var verify = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var remainingIds = await verify.Locations.AsNoTracking().Select(l => l.Id).ToListAsync();
        remainingIds.Should().Contain(newLocationId);
        remainingIds.Should().NotContain(oldLocationId);
    }

    [Theory]
    [InlineData(12, 5)]
    [InlineData(10, 5)]
    [InlineData(1, 1)]
    public async Task ArchiveOldLocationsAsync_MoreThanOneBatchOfOldRows_DeletesAllOldRowsAndKeepsRecentOnes(
        int oldRowCount,
        int batchSize)
    {
        const int recentRowCount = 3;
        using (var seed = _services.CreateScope())
        {
            var context = seed.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var vehicleId = await SeedVehicleAsync(context);
            var sessionId = await SeedSessionAsync(context, vehicleId, SessionStatus.Active, DateTime.UtcNow);
            for (var i = 0; i < oldRowCount; i++)
            {
                await SeedLocationAsync(context, vehicleId, sessionId, DateTime.UtcNow.AddDays(-40));
            }

            for (var i = 0; i < recentRowCount; i++)
            {
                await SeedLocationAsync(context, vehicleId, sessionId, DateTime.UtcNow.AddDays(-1));
            }
        }

        using (var scope = _services.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await CreateWorker(archiveBatchSize: batchSize).ArchiveOldLocationsAsync(context, CancellationToken.None);
        }

        using var verifyScope = _services.CreateScope();
        var verify = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var remaining = await verify.Locations.AsNoTracking().ToListAsync();
        remaining.Should().HaveCount(recentRowCount);
        remaining.Should().OnlyContain(l => l.CreatedAt > DateTime.UtcNow.AddDays(-30));
    }

    [Fact]
    public async Task ExecuteAsync_CancellationRequestedWhileRunning_ExitsWithoutThrowing()
    {
        int sessionId;
        using (var seed = _services.CreateScope())
        {
            var context = seed.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var vehicleId = await SeedVehicleAsync(context);
            sessionId = await SeedSessionAsync(context, vehicleId, SessionStatus.Active, DateTime.UtcNow.AddHours(-25));
        }

        var worker = CreateWorker(archiveBatchSize: 5000);
        using var cts = new CancellationTokenSource();

        await worker.StartAsync(cts.Token);

        // Wait until the first cleanup pass has run, so the worker is parked on its hourly timer.
        var firstPassCompleted = false;
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!firstPassCompleted && DateTime.UtcNow < deadline)
        {
            using var scope = _services.CreateScope();
            var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            firstPassCompleted = await context.TrackingSessions.AsNoTracking()
                .AnyAsync(s => s.Id == sessionId && s.Status == SessionStatus.Completed);
            if (!firstPassCompleted)
            {
                await Task.Delay(50);
            }
        }

        firstPassCompleted.Should().BeTrue("the first cleanup pass should run before cancellation");

        cts.Cancel();

        var act = () => worker.StopAsync(CancellationToken.None);
        await act.Should().NotThrowAsync();
    }

    /// <summary>
    /// SQLite cannot generate the rowversion value that <see cref="Vehicle.RowVersion"/> maps to, so the column
    /// is marked as client-provided to let seeded vehicles insert.
    /// </summary>
    private sealed class SqliteModelCustomizer : ModelCustomizer
    {
        public SqliteModelCustomizer(ModelCustomizerDependencies dependencies)
            : base(dependencies)
        {
        }

        public override void Customize(ModelBuilder modelBuilder, DbContext context)
        {
            base.Customize(modelBuilder, context);
            modelBuilder.Entity<Vehicle>().Property(v => v.RowVersion).ValueGeneratedNever();
        }
    }

    private SessionCleanupWorker CreateWorker(int archiveBatchSize) =>
        new(NullLogger<SessionCleanupWorker>.Instance, _services, archiveBatchSize);

    private static async Task<int> SeedVehicleAsync(ApplicationDbContext context)
    {
        var now = DateTime.UtcNow;
        var vehicle = new Vehicle
        {
            Name = "Test Vehicle",
            RegistrationNumber = $"REG-{Guid.NewGuid():N}",
            CreatedAt = now,
            UpdatedAt = now,
        };
        context.Vehicles.Add(vehicle);
        await context.SaveChangesAsync();
        return vehicle.Id;
    }

    private static async Task<int> SeedSessionAsync(
        ApplicationDbContext context,
        int vehicleId,
        SessionStatus status,
        DateTime updatedAt)
    {
        var session = new TrackingSession
        {
            SessionName = "Test Session",
            VehicleId = vehicleId,
            Status = status,
            StartTime = updatedAt,
            CreatedAt = updatedAt,
            UpdatedAt = updatedAt,
        };
        context.TrackingSessions.Add(session);
        await context.SaveChangesAsync();
        return session.Id;
    }

    private static async Task<int> SeedLocationAsync(
        ApplicationDbContext context,
        int vehicleId,
        int sessionId,
        DateTime createdAt)
    {
        var location = new Location
        {
            Latitude = 50.45,
            Longitude = 30.52,
            VehicleId = vehicleId,
            TrackingSessionId = sessionId,
            RecordedAt = createdAt,
            CreatedAt = createdAt,
            Timestamp = createdAt,
        };
        context.Locations.Add(location);
        await context.SaveChangesAsync();
        return location.Id;
    }
}
