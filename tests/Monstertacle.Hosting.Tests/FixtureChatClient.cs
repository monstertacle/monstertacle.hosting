using Microsoft.Extensions.AI;

namespace Monstertacle.Hosting.Tests;

internal sealed class FixtureChatClient(string prompt = "fixture", string output = "fixture output",
    bool holdResponse = false) : IChatClient
{
    private readonly TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int calls;
    public int Calls => Volatile.Read(ref calls);
    public Task Entered => entered.Task;

    public void Release() => release.TrySetResult();

    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Assert.Contains(messages, message => message.Role == ChatRole.User && message.Text == prompt);
        Interlocked.Increment(ref calls);
        entered.TrySetResult();
        if (holdResponse)
        {
            await release.Task.WaitAsync(TimeSpan.FromSeconds(40), cancellationToken);
        }

        return new ChatResponse(new ChatMessage(ChatRole.Assistant, output))
        {
            FinishReason = ChatFinishReason.Stop
        };
    }

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose() { }
}
