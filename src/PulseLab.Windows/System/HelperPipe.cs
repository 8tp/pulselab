using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;

namespace PulseLab.Windows.System;

/// <summary>What an elevated helper did. The text says what went wrong.</summary>
public sealed record HelperReply<T>(int Code, T? Value, string? Error)
{
    public const int Cancelled = 1223; // the user closed the administrator prompt

    public bool Success => Code == 0;
}

/// <summary>
/// Starts PulseLab again with administrator rights for one task and takes its answer from a pipe.
/// The elevated process writes no file in a folder that other programs of the user can change, and the answer
/// also arrives when somebody else signs in at the prompt.
/// </summary>
public static class HelperPipe
{
    private const string Prefix = "PulseLab.Helper.";
    private const string ReplyTo = "--reply";
    private const int NoAnswer = -1;

    private sealed record Message<T>(T? Value, string? Error);

    public static Task<HelperReply<T>> RunAsync<T>(string arguments, TimeSpan limit) =>
        RunAsync<T>(limit, id => AffinityService.RunElevated($"{arguments} {ReplyTo} {id}"));

    internal static async Task<HelperReply<T>> RunAsync<T>(TimeSpan limit, Func<string, int> run)
    {
        string id = Guid.NewGuid().ToString("N");
        using var pipe = Listen(id);
        using var timeout = new CancellationTokenSource(limit);
        var connected = pipe.WaitForConnectionAsync(timeout.Token);
        var exit = Task.Run(() => run(id));
        if (await Task.WhenAny(connected, exit) == exit)
        {
            // A helper that ended without connecting has only its exit code. One that was quick is about to show up here.
            await Task.WhenAny(connected, Task.Delay(500));
            if (!connected.IsCompletedSuccessfully)
            {
                await timeout.CancelAsync();
                try { await connected; }
                catch (Exception ex) when (ex is OperationCanceledException or IOException) { }
                int alone = await exit;
                return new(alone == 0 ? NoAnswer : alone, default, null);
            }
        }

        await connected;
        Message<T>? message = null;
        try { message = await JsonSerializer.DeserializeAsync<Message<T>>(pipe, cancellationToken: timeout.Token); }
        catch (JsonException) { } // It ended before or while it answered.
        int code = await exit.WaitAsync(timeout.Token);
        return message == null ? new(code == 0 ? NoAnswer : code, default, null) : new(code, message.Value, message.Error);
    }

    /// <summary>The name to answer to, taken off the end of the arguments. Null when a person started the helper.</summary>
    public static string? TakeReply(ref string[] args)
    {
        if (args is not [.., ReplyTo, var id] || !Guid.TryParseExact(id, "N", out _)) return null;
        args = args[..^2];
        return id;
    }

    /// <summary>Does the work and sends the answer. It connects first, so nothing starts once PulseLab is gone.</summary>
    public static int Answer<T>(string id, Func<HelperReply<T>> work)
    {
        // Anonymous, so whoever listens can never act with the rights of this process.
        using var pipe = new NamedPipeClientStream(".", Prefix + id, PipeDirection.Out, PipeOptions.Asynchronous, TokenImpersonationLevel.Anonymous);
        try { pipe.Connect(5000); }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException) { return NoAnswer; }

        HelperReply<T> reply;
        try { reply = work(); }
        catch (Exception ex) { reply = new(1, default, ex.Message); }

        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            JsonSerializer.SerializeAsync(pipe, new Message<T>(reply.Value, reply.Error), cancellationToken: timeout.Token).GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException) { } // PulseLab was closed meanwhile

        return reply.Code;
    }

    /// <summary>Open to this user and to administrators, because another account may answer the administrator prompt.</summary>
    private static NamedPipeServerStream Listen(string id)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var security = new PipeSecurity();
        foreach (var sid in new[] { identity.User!, new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null) })
            security.AddAccessRule(new PipeAccessRule(sid, PipeAccessRights.FullControl, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(Prefix + id, PipeDirection.In, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance, 65536, 0, security);
    }
}
