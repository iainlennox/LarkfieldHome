# 3. Use an outbox, and handle messages locally for now

The approval and its message are saved together. A background service delivers the message through `IMessageSender`, whose local version calls the handler directly. This keeps the demo runnable on a laptop. It hasn't been tested against Azure Service Bus.
