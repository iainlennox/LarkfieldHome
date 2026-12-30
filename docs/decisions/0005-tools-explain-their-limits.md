# 5. Tools say what they leave out

The first run against a real model kept every safety rule, but gave misleading answers because of the tools:

- Orders from other warehouses were hidden without saying so. The model took "not in the list" to mean "not late".
- One old stock figure set the age of the whole report, so all of it was described as a day old.
- A declined request came back without a reason, and the model blamed the system.

Tools now state their scope, each figure carries its own age, and a declined request says who declined it. That still left some wrong conclusions about single orders, so `get_order` was added. It gives the same reply for an order that's hidden and one that doesn't exist.

The transcripts from all three rounds are in `eval-results`. The first round's checks passed some of these answers, so read transcripts as well as scores.
