namespace ged_banque.Security;

/// <summary>Marks the actions an administrator may reach while the second factor is not yet enrolled (the enrolment itself).</summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class, AllowMultiple = false)]
public sealed class AllowDuringMfaEnrollmentAttribute : Attribute;
