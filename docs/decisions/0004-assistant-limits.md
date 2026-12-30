# 4. Limit the assistant through its tools

The assistant's tools work as the signed-in person. Warehouse staff only get their own warehouse's data, and have no tool for requesting transfers. Requests wait for the user to confirm them, and then go through `TransferService` like any other. Nobody's assistant has a tool for approving.

If the model fails just after a confirmation, the decision is removed from the conversation. Leaving it there would have made the same request again with the next question.
