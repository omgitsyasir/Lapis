using System;
using System.Threading.Tasks;
using Lapis.SDK.Models;

namespace Lapis.SDK.Hubs;

public interface IChatHubClient
{
    Task AddedToThreadAsync(ChatThread thread);
    Task ReceiveMessagesAsync(Guid threadId, ChatMessage[] messages);
    Task ReceiveMessageAsync(Guid threadId, ChatMessage message);
    Task StartTypingAsync(Guid threadId, string userIdentifier);
    Task StopTypingAsync(Guid threadId, string userIdentifier);
}

