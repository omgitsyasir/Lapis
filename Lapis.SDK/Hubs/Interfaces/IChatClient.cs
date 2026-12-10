using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Lapis.SDK.Models;

namespace Lapis.SDK.Hubs;

public interface IChatClient
{
    Task AddedToThreadAsync(ChatThread thread);
    Task ReceiveMessagesAsync(Guid threadId, IEnumerable<ChatMessage> messages);
    Task ReceiveMessageAsync(Guid threadId, ChatMessage message);
    Task StartTypingAsync(Guid threadId, string userIdentifier);
    Task StopTypingAsync(Guid threadId, string userIdentifier);
}



