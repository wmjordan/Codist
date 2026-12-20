using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Text;
using TestProject;

namespace TestProject2.Types.Record;


// ──────────────────────────────────────────────
// 1. Positional record class (minimal form)
//    - record keyword + positional parameter list + semicolon body
//    - class keyword omitted
// ──────────────────────────────────────────────
[ApiVersion(9)]
public record Person(string FirstName, string LastName);

// ──────────────────────────────────────────────
// 2. Explicit record class keyword
//    - Semantically identical to 1, but class is written explicitly
// ──────────────────────────────────────────────
[ApiVersion(9)]
public record class Employee(string Name, int Id);

// ──────────────────────────────────────────────
// 3. Positional record class + body (explicit members)
//    - Positional parameters coexist with explicit properties
//    - Explicit properties can override the default behavior of positional properties
// ──────────────────────────────────────────────
[ApiVersion(9)]
public record PersonWithBody(string FirstName, string LastName)
{
    public string FullName => $"{FirstName} {LastName}";
    public string[] PhoneNumbers { get; init; } = [];
}

// ──────────────────────────────────────────────
// 4. record class inheritance (only record class supports this)
//    - Positional parameters are passed through the base constructor
// ──────────────────────────────────────────────
[ApiVersion(9)]
public abstract record PersonBase(string FirstName, string LastName);
[ApiVersion(9)]
public record Teacher(string FirstName, string LastName, int Grade)
    : PersonBase(FirstName, LastName);

// ──────────────────────────────────────────────
// 5. Positional record struct (mutable properties by default)
//    - struct keyword cannot be omitted
// ──────────────────────────────────────────────
[ApiVersion(9)]
public record struct Point(double X, double Y, double Z);

// ──────────────────────────────────────────────
// 6. readonly record struct (immutable positional properties)
//    - readonly modifier appears before record
// ──────────────────────────────────────────────
[ApiVersion(9)]
public readonly record struct ImmutablePoint(double X, double Y);

// ──────────────────────────────────────────────
// 7. record struct + body (explicit mutable/immutable mix)
//    - Explicitly declare set accessors
// ──────────────────────────────────────────────
[ApiVersion(9)]
public record struct MutablePoint
{
    public double X { get; set; }
    public double Y { get; set; }
    public double Z { get; init; }
}

// ──────────────────────────────────────────────
// 8. Standard-property record class without positional parameters
//    - Data members are defined using traditional property syntax
// ──────────────────────────────────────────────
[ApiVersion(9)]
public record Product
{
    public required string Name { get; init; }
    public decimal Price { get; set; }
}

// ──────────────────────────────────────────────
// 9. Attribute targets (property: / field: / param:)
//    - Attributes on positional parameters can specify an application target
// ──────────────────────────────────────────────
[ApiVersion(9)]
public record JsonPerson(
    [property: DisplayName("firstName")] string FirstName,
    [property: DisplayName("lastName")] string LastName);

// ──────────────────────────────────────────────
// 10. Positional parameters mapped to explicit fields (instead of auto-properties)
//     - Commonly used when strict control over accessibility or mutability is needed
// ──────────────────────────────────────────────
[ApiVersion(9)]
public record PersonWithField(string FirstName, string LastName, string Id)
{
    internal readonly string Id = Id;   // Positional parameter assigned to a field
}

// ──────────────────────────────────────────────
// 11. Additional members beyond the primary constructor
//     - Positional records can also have other properties and methods
// ──────────────────────────────────────────────
[ApiVersion(9)]
public record Measurement(string Label, double Value)
{
    public DateTime Timestamp { get; init; } = DateTime.UtcNow;
    public double Scaled => Value * 100;
}

// ──────────────────────────────────────────────
// 12. with expressions and deconstruction
//     - Usage-side syntax, but also important for syntax analysis
// ──────────────────────────────────────────────
[ApiVersion(9)]
public static class UsageExamples
{
    public static void Demonstrate()
    {
        // with expression: works for both record class and record struct
        var p1 = new Person("Nancy", "Davolio");
        var p2 = p1 with { FirstName = "John" };

        var pt1 = new Point(1, 2, 3);
        var pt2 = pt1 with { Y = 20 };

        // Deconstruction: the compiler synthesizes Deconstruct for positional records
        var (first, last) = p1;
        var (x, y, z) = pt1;

        // Value equality (at the syntax level, this appears as overloaded == behavior on records)
        var equal = p1 == p2;  // false
    }
}