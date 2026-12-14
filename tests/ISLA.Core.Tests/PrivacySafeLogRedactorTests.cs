using ISLA.Core.Diagnostics;
using Xunit;

namespace ISLA.Core.Tests;

public sealed class PrivacySafeLogRedactorTests
{
    [Fact]
    public void RedactMasksTokensPasswordsUrlCredentialsAndUserProfile()
    {
        const string input = @"Bearer eyJhbGciOiJIUzI1NiJ9.payload token=secret123 https://alice:hunter2@example.com/api C:\Users\alice\Documents\notes.txt";
        string output = PrivacySafeLogRedactor.Redact(input, @"C:\Users\alice");

        Assert.DoesNotContain("eyJhbGciOiJIUzI1NiJ9", output, StringComparison.Ordinal);
        Assert.DoesNotContain("secret123", output, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", output, StringComparison.Ordinal);
        Assert.DoesNotContain(@"C:\Users\alice", output, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Bearer [REDACTED]", output, StringComparison.Ordinal);
        Assert.Contains("token=[REDACTED]", output, StringComparison.Ordinal);
        Assert.Contains("https://[REDACTED]@example.com/api", output, StringComparison.Ordinal);
        Assert.Contains(@"%USERPROFILE%\Documents\notes.txt", output, StringComparison.Ordinal);
    }
}
