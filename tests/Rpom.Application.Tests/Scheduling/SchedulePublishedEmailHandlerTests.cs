using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using NSubstitute;
using Rpom.Application.Abstraction.Email;
using Rpom.Application.Scheduling.EventHandlers;
using Rpom.Domain.Access;
using Rpom.Domain.Operations;
using Rpom.Domain.Scheduling;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Scheduling;

public sealed class SchedulePublishedEmailHandlerTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;
    private int _publishedScheduleId;
    private int _staffAId; // a@x.com
    private int _staffBId; // b@x.com

    public async Task InitializeAsync()
    {
        await _db.StartAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(_db.GetConnectionString(),
                o => o.MigrationsHistoryTable(HistoryRepository.DefaultTableName, Schemas.Default).UseVector())
            .UseSnakeCaseNamingConvention()
            .Options;
        _ctx = new ApplicationDbContext(options);
        await _ctx.Database.MigrateAsync();

        var now = DateTime.UtcNow;
        var role = new Role { Code = "CASHIER", Name = "Cashier", IsSystemRole = true, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var a = new StaffAccount { Username = "a", PasswordHash = "x", FullName = "Nhân viên A", Email = "a@x.com", Role = role, IsActive = true, IsLocked = false, CreatedAt = now, UpdatedAt = now };
        var b = new StaffAccount { Username = "b", PasswordHash = "x", FullName = "Nhân viên B", Email = "b@x.com", Role = role, IsActive = true, IsLocked = false, CreatedAt = now, UpdatedAt = now };
        var noEmail = new StaffAccount { Username = "n", PasswordHash = "x", FullName = "No Email", Email = null, Role = role, IsActive = true, IsLocked = false, CreatedAt = now, UpdatedAt = now };
        var shift = new Shift { Code = "S", Name = "Ca sáng", BeginTime = new TimeOnly(6, 0), EndTime = new TimeOnly(14, 0), IsActive = true, CreatedAt = now, UpdatedAt = now };
        _ctx.AddRange(role, a, b, noEmail, shift);
        await _ctx.SaveChangesAsync();
        _staffAId = a.Id; _staffBId = b.Id;

        var week = new DateOnly(2026, 8, 3);
        var sch = new Schedule
        {
            WeekStartDate = week, Status = ScheduleStatus.Published, GenerationType = ScheduleGenerationType.Manual,
            PublishedAt = now, CreatedAt = now, UpdatedAt = now,
            Assignments =
            {
                new ScheduleAssignment { WorkDate = week, ShiftId = shift.Id, RoleId = role.Id, StaffAccountId = a.Id, CreatedAt = now, UpdatedAt = now },
                new ScheduleAssignment { WorkDate = week, ShiftId = shift.Id, RoleId = role.Id, StaffAccountId = b.Id, CreatedAt = now, UpdatedAt = now },
                new ScheduleAssignment { WorkDate = week, ShiftId = shift.Id, RoleId = role.Id, StaffAccountId = noEmail.Id, CreatedAt = now, UpdatedAt = now }, // skipped: no email
                new ScheduleAssignment { WorkDate = week, ShiftId = shift.Id, RoleId = role.Id, StaffAccountId = null, CreatedAt = now, UpdatedAt = now }         // skipped: empty slot
            }
        };
        _ctx.Schedules.Add(sch);
        await _ctx.SaveChangesAsync();
        _publishedScheduleId = sch.Id;
    }

    public async Task DisposeAsync()
    {
        await _ctx.DisposeAsync();
        await _db.DisposeAsync();
    }

    [Fact]
    public async Task Handle_EmailsEachAssignedStaffWithEmail()
    {
        var sender = Substitute.For<IEmailSender>();
        List<EmailMessage> captured = [];
        sender.SendManyAsync(Arg.Do<IEnumerable<EmailMessage>>(m => captured = m.ToList()), Arg.Any<CancellationToken>());

        var handler = new SchedulePublishedEmailHandler(_ctx, sender);
        await handler.Handle(new SchedulePublishedDomainEvent(_publishedScheduleId), CancellationToken.None);

        captured.Select(m => m.ToAddress).Should().BeEquivalentTo(["a@x.com", "b@x.com"]);
    }

    [Fact]
    public async Task ReassignedHandler_EmailsPreviousAndNewStaff()
    {
        var sender = Substitute.For<IEmailSender>();
        List<EmailMessage> captured = [];
        sender.SendManyAsync(Arg.Do<IEnumerable<EmailMessage>>(m => captured = m.ToList()), Arg.Any<CancellationToken>());

        var handler = new ScheduleAssignmentReassignedEmailHandler(_ctx, sender);
        await handler.Handle(
            new ScheduleAssignmentReassignedDomainEvent(1, _staffAId, _staffBId, new DateOnly(2026, 8, 3)),
            CancellationToken.None);

        captured.Select(m => m.ToAddress).Should().BeEquivalentTo(["a@x.com", "b@x.com"]);
    }
}
