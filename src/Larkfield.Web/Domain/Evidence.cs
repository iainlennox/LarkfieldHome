namespace Larkfield.Web.Domain;

/// <summary>A value with where it came from and when it was correct.</summary>
public record Evidence<T>(T Value, string Source, DateTimeOffset AsOf);
