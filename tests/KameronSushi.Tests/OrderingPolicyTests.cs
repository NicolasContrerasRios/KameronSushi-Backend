using KameronSushi.Application.Ordering;
using Xunit;
namespace KameronSushi.Tests;
public sealed class OrderingPolicyTests
{
    private static readonly DateOnly Monday=new(2026,12,14);
    private static DateTimeOffset At(DateOnly d,int h,int m=0)=>OrderingPolicy.At(d,new(h,m),false);
    private static OrderingSchedule Schedule(int day=1, int closes=0, int cutoff=30)=>new(true,cutoff,
        Enumerable.Range(0,7).Select(x=>new OrderingDay(x,x==day,new(18,0),new(closes,0))).ToArray());
    private static OrderingShift Shift(DateOnly? date=null,long id=7)=>new(id,At(date??Monday,17),15,30);
    private static OrderingOverride Normal=>new(null,false,null);

    [Fact] public void OpeningInclusiveCutoffExclusiveAndShiftStillExists()
    {
        var schedule=Schedule(); var shift=Shift();
        Assert.False(OrderingPolicy.Evaluate(schedule,Normal,shift,At(Monday,17,59)).IsOpen);
        Assert.True(OrderingPolicy.Evaluate(schedule,Normal,shift,At(Monday,18)).IsOpen);
        Assert.True(OrderingPolicy.Evaluate(schedule,Normal,shift,At(Monday,23,29)).IsOpen);
        var cutoff=OrderingPolicy.Evaluate(schedule,Normal,shift,At(Monday,23,30));
        Assert.False(cutoff.IsOpen);
        Assert.Equal(At(Monday,23,30),cutoff.AcceptingUntil);
        Assert.Equal(7,shift.Id); // Policy never closes cash accounting.
    }
    [Fact] public void OvernightUsesOpeningDaysScheduleEvenWhenNextDayIsDisabled()
    {
        var now=At(Monday.AddDays(1),0,20);
        Assert.True(OrderingPolicy.Evaluate(Schedule(closes:1),Normal,Shift(),now).IsOpen);
        Assert.False(OrderingPolicy.Evaluate(Schedule(closes:1),Normal,Shift(),At(Monday.AddDays(1),0,30)).IsOpen);
    }
    [Fact] public void ShiftOpenedAfterMidnightBelongsToPreviousBusinessDay()
    {
        var shift=new OrderingShift(7,At(Monday.AddDays(1),0,5),15,30);
        var schedule=Schedule(closes:1) with { Days=Schedule(closes:1).Days.Select(x=>x with { Enabled=true }).ToArray() };
        Assert.True(OrderingPolicy.Evaluate(schedule,Normal,shift,At(Monday.AddDays(1),0,10)).IsOpen);
        var next=OrderingPolicy.Evaluate(schedule,Normal,shift,At(Monday.AddDays(1),19));
        Assert.False(next.IsOpen); Assert.True(next.StaleShift);
    }
    [Fact] public void ClosedDayAndNoShiftNeverReceive()
    {
        Assert.False(OrderingPolicy.Evaluate(Schedule(),Normal,null,At(Monday,19)).IsOpen);
        Assert.False(OrderingPolicy.Evaluate(Schedule(),Normal,Shift(Monday.AddDays(1)),At(Monday.AddDays(1),19)).IsOpen);
    }
    [Fact] public void ForgottenPreviousDaysShiftDoesNotReopenNextDay()
    {
        var schedule=Schedule() with { Days=Schedule().Days.Select(x=>x with { Enabled=true }).ToArray() };
        var result=OrderingPolicy.Evaluate(schedule,Normal,Shift(),At(Monday.AddDays(1),19));
        Assert.False(result.IsOpen); Assert.True(result.StaleShift);
    }
    [Fact] public void PauseIsScopedToOneShiftAndResumeDoesNotBypassCutoff()
    {
        var paused=new OrderingOverride(7,true,null);
        Assert.False(OrderingPolicy.Evaluate(Schedule(),paused,Shift(),At(Monday,19)).IsOpen);
        Assert.True(OrderingPolicy.Evaluate(Schedule(),paused,Shift(id:8),At(Monday,19)).IsOpen);
        Assert.False(OrderingPolicy.Evaluate(Schedule(),Normal,Shift(),At(Monday,23,45)).IsOpen);
    }
    [Fact] public void ExtensionExpiresAtExactTimeAndNeverAppliesToNextShift()
    {
        var extended=new OrderingOverride(7,false,At(Monday.AddDays(1),0,30));
        Assert.True(OrderingPolicy.Evaluate(Schedule(),extended,Shift(),At(Monday.AddDays(1),0,29)).IsOpen);
        Assert.False(OrderingPolicy.Evaluate(Schedule(),extended,Shift(),At(Monday.AddDays(1),0,30)).IsOpen);
        Assert.False(OrderingPolicy.Evaluate(Schedule(),extended,Shift(id:8),At(Monday.AddDays(1),0,20)).IsOpen);
    }
    [Fact] public void ExtensionCannotReviveAnOldShiftOrBypassTwoHourLimit()
    {
        var malicious=new OrderingOverride(7,false,At(Monday.AddDays(1),4));
        Assert.False(OrderingPolicy.Evaluate(Schedule(),malicious,Shift(),At(Monday.AddDays(1),3)).IsOpen);
    }
    [Fact] public void TimeUsesChileRegardlessOfSuppliedOffset()
    {
        var utc=At(Monday,19);
        Assert.Equal(OrderingPolicy.Evaluate(Schedule(),Normal,Shift(),utc),
            OrderingPolicy.Evaluate(Schedule(),Normal,Shift(),utc.ToOffset(TimeSpan.FromHours(9))));
    }
    [Fact] public void ValidationRejectsMissingDaysEqualTimesAndCutoffLongerThanWindow()
    {
        Assert.Throws<ArgumentException>(()=>OrderingPolicy.Validate(new(true,30,[])));
        Assert.Throws<ArgumentException>(()=>OrderingPolicy.Validate(Schedule() with { CutoffMinutes=241 }));
        Assert.Throws<ArgumentException>(()=>OrderingPolicy.Validate(Schedule() with {
            Days=Schedule().Days.Select(x=>x with { Closes=x.Opens }).ToArray() }));
        Assert.Throws<ArgumentException>(()=>OrderingPolicy.Validate(Schedule(closes:19,cutoff:60)));
        Assert.Throws<ArgumentException>(()=>OrderingPolicy.Validate(OrderingPolicy.Default with { Enabled=true }));
    }
    [Fact] public void ValidationRejectsOverlappingSundayAndMondayButAllowsOvernight()
    {
        OrderingPolicy.Validate(Schedule(closes:1));
        var days=Schedule(day:0,closes:2).Days.Select(x=>x.Day==1 ? x with { Enabled=true,Opens=new(1,0),Closes=new(3,0) } : x).ToArray();
        Assert.Throws<ArgumentException>(()=>OrderingPolicy.Validate(new(true,30,days)));
    }
    [Fact] public void ChileClockChangesHandleSkippedAndRepeatedHours()
    {
        var spring=new DateOnly(2026,9,6);
        Assert.True(OrderingPolicy.Chile.IsInvalidTime(spring.ToDateTime(new(0,30))));
        var normalized=TimeZoneInfo.ConvertTime(OrderingPolicy.At(spring,new(0,30),true),OrderingPolicy.Chile);
        Assert.Equal(new TimeOnly(1,0),TimeOnly.FromDateTime(normalized.DateTime));
        var autumn=new DateOnly(2026,4,4);
        Assert.True(OrderingPolicy.Chile.IsAmbiguousTime(autumn.ToDateTime(new(23,30))));
        Assert.Equal(TimeSpan.FromHours(1),OrderingPolicy.At(autumn,new(23,30),true)-OrderingPolicy.At(autumn,new(23,30),false));
    }

    [Fact] public void ManualModePreservesExistingOperationUntilHoursAreConfigured()
    {
        var config=OrderingPolicy.Default;
        Assert.True(OrderingPolicy.Evaluate(config,Normal,Shift(),At(Monday,3)).IsOpen);
        Assert.False(OrderingPolicy.Evaluate(config,new(7,true,null),Shift(),At(Monday,3)).IsOpen);
    }
}
