using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace TestProject2.Language.AttributeTarget;

// ──────────────────────────────────────────────
// 1. Method vs. return value
// ──────────────────────────────────────────────
public class MethodTargetSample
{
	// No target → defaults to the method itself.
	[Obsolete("Applies to the method")]
	public bool IsValid() => true;

	// 'return:' → applies to the return value.
	[return: MarshalAs(UnmanagedType.Bool)]
	public bool IsValidWithReturnTarget() => true;

	// 'method:' → explicitly applies to the method.
	[method: Obsolete("Explicit method target")]
	public void ExplicitMethodTarget() { }
}

// ──────────────────────────────────────────────
// 2. Record positional parameters
// ──────────────────────────────────────────────
public record Person(
	// 'property:' → applies to the generated positional property.
	[property: Description("firstName")] string FirstName,

	// 'field:' → applies to the compiler-generated backing field.
	[field: NonSerialized] string MiddleName,

	// 'param:' → applies to the primary constructor parameter itself.
	[param: Demo] string LastName);

// ──────────────────────────────────────────────
// 3. Property accessors
// ──────────────────────────────────────────────
public class AccessorTargetSample
{
	private string _value = string.Empty;

	public string Value {
		// 'method:' → applies to the get accessor method.
		[method: Obsolete("Getter is obsolete")]
		get => _value;

		// 'param:' → applies to the implicit 'value' parameter of the setter.
		[param: Demo]
		set => _value = value;
	}
}

// ──────────────────────────────────────────────
// 4. Events (corrected)
// ──────────────────────────────────────────────
public class EventTargetSample
{
	// Field-like event (no explicit accessors):
	// 'field:', 'method:' are all valid here.
	[field: NonSerialized]
	[method: Description("Add/remove accessors are obsolete")]
	public event EventHandler MyEvent;

	// Event with explicit accessors:
	[event: Description("MyEvent binder")]
	public event EventHandler AnotherEvent {
		[param: Description("attach event")]
		[method: Description("map to MyEvent")]
        add { MyEvent += value; }
		[param: Description("detach event")]
		remove { MyEvent -= value; }
	}
}

// ──────────────────────────────────────────────
// 5. Indexers
// ──────────────────────────────────────────────
public class IndexerTargetSample
{
	private readonly Dictionary<string, string> _items = new();

	// 'property:' → applies to the indexer property itself.
	// 'param:' → applies to the indexer parameter 'key'.
	[property: Description("default")]
    public string this[[param: Demo] string key] {
		get => _items[key];
		set => _items[key] = value;
	}
}

// ──────────────────────────────────────────────
// 6. Delegates
// ──────────────────────────────────────────────
// 'type:' → applies to the delegate type itself.
// 'return:' → applies to the delegate's return value.
[type: Demo]
[return: MarshalAs(UnmanagedType.Bool)]
public delegate int MyDelegate(string input);

// ──────────────────────────────────────────────
// 7. Generic type parameters
// ──────────────────────────────────────────────
public class GenericTargetSample<
	// 'typevar:' → applies to the type parameter T.
	[typevar: Demo] T>
{
}

// Dummy attributes used only for illustration.
public sealed class DemoAttribute : Attribute { }

