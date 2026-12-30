# 2. Keep the transfer rules in one service

Permission, stock and freshness are checked in `TransferService`, and checked again when a transfer is approved. The same rules then apply to a person, a scheduled job or an agent, and don't depend on a prompt or a hidden button.

Approvals run one at a time in a serializable transaction, so two transfers can't use the same free stock.
