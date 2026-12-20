using Microsoft.EntityFrameworkCore;
using TaskMind.API.Services;
using TaskMind.Application.Common.Interfaces;
using TaskMind.Domain.Entities;
using TaskMind.Domain.ValueObjects;
using TaskMind.Infrastructure.Persistence;

// Run against a disposable PostgreSQL database.
var options = new DbContextOptionsBuilder<ApplicationDbContext>()
    .UseNpgsql(Environment.GetEnvironmentVariable("EVENT_MOVE_TEST_DB") ?? throw new Exception("Set EVENT_MOVE_TEST_DB")).Options;
await using var db = new ApplicationDbContext(options);
await db.Database.EnsureCreatedAsync();
var user = new User("Test",Email.Create($"{Guid.NewGuid()}@example.test"),"test");
var date=DateOnly.FromDateTime(DateTime.UtcNow).AddDays(1);
var meeting=new Event(user.Id,"Робоча зустріч",date,false,new(8,0),new(9,0),Color.Create("#8267EC"));
db.Add(user); db.Add(meeting); await db.SaveChangesAsync();
var service = new PlannerScheduling(db,new Actor(user.Id),null!,null!,null!,null!);
var request=new PlannerScheduling.Intent("schedule",null,date,510,null,null,EventTitle:meeting.Title);
var preview=await service.Resolve(date,"UTC",TimeZoneInfo.Utc,request,default);
var proposal=preview.Proposal ?? throw new Exception("Move overlapping its own interval was rejected.");
if (await service.Apply(proposal,default)!=meeting.Id) throw new Exception("The event identity changed.");
db.ChangeTracker.Clear();
var saved=await db.Events.SingleAsync(e=>e.UserId==user.Id);
if(saved.Id!=meeting.Id || saved.StartTime!=new TimeOnly(8,30) || saved.EndTime!=new TimeOnly(9,30))
    throw new Exception("Move did not preserve the record and duration.");
try { await service.Apply(proposal,default); throw new Exception("Stale preview accepted."); }
catch(PlannerScheduling.Failure e) when(e.Status==409) {}
db.Add(new Event(user.Id,meeting.Title,date,false,new(11,0),new(12,0),meeting.Color));
await db.SaveChangesAsync();
if((await service.Resolve(date,"UTC",TimeZoneInfo.Utc,request,default)).Proposal!=null)
    throw new Exception("Ambiguous event move should ask which occurrence to move.");
Console.WriteLine("Event move, stale replay and ambiguity checks passed.");

record Actor(Guid UserId):ICurrentUserService { public string Email=>"test@example.test"; }
