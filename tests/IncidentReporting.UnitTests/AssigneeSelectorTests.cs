using IncidentReporting.Application.Incidents.Assignment;
using IncidentReporting.Domain.Entities;
using IncidentReporting.Domain.Enums;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace IncidentReporting.UnitTests;

public class AssigneeSelectorTests
{
    private static ApplicationUser User(string name, UserRole role = UserRole.Engineer, bool isActive = true, params IncidentCategory[] specialties)
    {
        var id = Guid.NewGuid();
        return new ApplicationUser
        {
            Id = id,
            FullName = name,
            Role = role,
            IsActive = isActive,
            Specialties = specialties.Select(c => new EngineerSpecialty { UserId = id, Category = c }).ToList()
        };
    }

    private static Dictionary<Guid, int> Load(params (ApplicationUser User, int Open)[] entries) =>
        entries.ToDictionary(e => e.User.Id, e => e.Open);

    [Fact]
    public void PrefersASpecialistEvenWhenOthersAreLessBusy()
    {
        var specialist = User("Nina", specialties: IncidentCategory.Network);
        var idle = User("Ian");

        var choice = AssigneeSelector.Choose(new[] { specialist, idle }, IncidentCategory.Network, Load((specialist, 5), (idle, 0)));

        Assert.Equal(specialist, choice!.User);
        Assert.True(choice.IsSpecialist);
        Assert.Equal(5, choice.OpenIncidents);
    }

    [Fact]
    public void PicksTheLeastBusySpecialist()
    {
        var busy = User("Bob", specialties: IncidentCategory.Database);
        var calm = User("Cara", specialties: IncidentCategory.Database);

        var choice = AssigneeSelector.Choose(new[] { busy, calm }, IncidentCategory.Database, Load((busy, 3), (calm, 1)));

        Assert.Equal(calm, choice!.User);
    }

    [Fact]
    public void FallsBackToTheLeastBusyEngineerWithoutSpecialist()
    {
        var a = User("Alice", specialties: IncidentCategory.Network);
        var b = User("Bruno");

        var choice = AssigneeSelector.Choose(new[] { a, b }, IncidentCategory.Security, Load((a, 2)));

        Assert.Equal(b, choice!.User);
        Assert.False(choice.IsSpecialist);
    }

    [Fact]
    public void IgnoresInactiveUsersReportersAndAdmins()
    {
        var inactive = User("Inactive", isActive: false, specialties: IncidentCategory.Access);
        var reporter = User("Reporter", UserRole.Reporter, specialties: IncidentCategory.Access);
        var admin = User("Admin", UserRole.Admin, specialties: IncidentCategory.Access);
        var engineer = User("Engineer");

        var choice = AssigneeSelector.Choose(new[] { inactive, reporter, admin, engineer }, IncidentCategory.Access, new Dictionary<Guid, int>());

        Assert.Equal(engineer, choice!.User);
    }

    [Fact]
    public void BreaksTiesByName()
    {
        var zoe = User("Zoe");
        var adam = User("adam");

        var choice = AssigneeSelector.Choose(new[] { zoe, adam }, IncidentCategory.Other, new Dictionary<Guid, int>());

        Assert.Equal(adam, choice!.User);
    }

    [Fact]
    public void ReturnsNullWithoutAnyActiveEngineer()
    {
        var choice = AssigneeSelector.Choose(new[] { User("Admin", UserRole.Admin) }, IncidentCategory.Other, new Dictionary<Guid, int>());

        Assert.Null(choice);
    }
}
