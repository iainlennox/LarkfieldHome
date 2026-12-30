using System.Security.Claims;
using Larkfield.Web.Data;

namespace Larkfield.Web.Services;

/// <summary>Starts at the demo's date each time the application starts, then runs at normal speed.</summary>
public class DemoClock : TimeProvider
{
    private readonly long started = System.GetTimestamp();
    public override DateTimeOffset GetUtcNow() => SeedData.Now + System.GetElapsedTime(started);
}

public static class Roles { public const string Planner = "Planner"; public const string Manager = "Manager"; public const string Warehouse = "Warehouse"; }

/// <summary>Invented people for the demo. There are no passwords, so sign-in only works in Development.</summary>
public record Persona(string Key, string Name, string Role, string? Warehouse)
{
    public static readonly Persona[] All =
    [
        new("planner", "Ailsa Grant", Roles.Planner, null),
        new("manager", "Tom Reid", Roles.Manager, null),
        new("leeds", "Priya Shah", Roles.Warehouse, Warehouses.Leeds),
        new("glasgow", "Euan Kerr", Roles.Warehouse, Warehouses.Glasgow),
    ];

    public ClaimsPrincipal ToPrincipal(string scheme)
    {
        var claims = new List<Claim> { new(ClaimTypes.Name, Name), new(ClaimTypes.Role, Role) };
        if (Warehouse is not null) claims.Add(new Claim("warehouse", Warehouse));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, scheme));
    }
}
