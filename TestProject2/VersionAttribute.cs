using System;

namespace TestProject;

/// <summary>
/// This attribute denotes the .NET version which introduced features within annotated type or member. It does nothing except for reference.
/// </summary>
[AttributeUsage(AttributeTargets.All)]
internal sealed class VersionAttribute : Attribute
{
	public Version Version { get; }
	public VersionAttribute(int major) {
		Version = new Version(major, 0);
	}
	public VersionAttribute(int major, int minor) {
		Version = new Version(major, minor);
	}
}
