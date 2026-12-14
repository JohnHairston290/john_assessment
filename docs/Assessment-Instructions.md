# Senior .NET Engineer – Take-Home Assessment
## Store Order Intake Service

**Time limit:** 3–4 hours of focused work. We would rather see a smaller, well-reasoned solution than a large unfinished one.
**AI tools:** Expected and encouraged (GitHub Copilot, ChatGPT, Claude, and so on). Include your AI artifacts with your submission (see Deliverables).

---

### Background

A retailer fulfills online orders from its stores instead of from a warehouse. An upstream Order Management System (OMS) promises delivery dates to customers and routes each order to a specific store and carrier. Capacity can change between the moment OMS makes the promise and the moment the order reaches the store. A store might be shut off for weather, or another order might take the last slot.

You are building the store's **order intake service**. It makes the final, authoritative decision to **accept** or **reject** each order, then tells OMS the result so OMS can re-route rejected orders quickly.

### Provided files

| File | Contents |
|------|----------|
| `data/capacity-config.json` | Stores, effective-dated base weekly schedules, date overrides, shut-offs, and carrier pickup windows with buffers and blackout dates |
| `data/order-messages.json` | A sequence of messages as they arrive from OMS, **in arrival order** |

### Business rules

1. **Capacity** is per store, per ship date, shared across all carriers. It has two limits: `maxOrders` and `maxItems`, where items is the sum of quantities.
2. **Resolving capacity for a date:**
   - Start with the base schedule whose `effectiveFrom` is the latest one on or before the date.
   - A date override replaces the base values for that date.
   - A shut-off sets capacity to zero and takes precedence over everything else.
3. **Carrier rules:**
   - The carrier must be assigned to the store, and the ship date must not be one of the carrier's blackout dates.
   - **Order cutoff** = pickup window start − `fulfillmentBufferMinutes`, in the store's **local time** on the ship date. An order whose `sentAt` is after the cutoff cannot be accepted for that ship date.
   - **Staging deadline** = pickup window start − `stagingBufferMinutes`.
4. **Rejections** must include reason codes for **every** failing dimension. Codes:
   - `NO_ORDER_CAPACITY`
   - `NO_ITEM_CAPACITY`
   - `CARRIER_UNAVAILABLE`
   - `PAST_CUTOFF`
   - `STORE_SHUT_OFF`
5. **Delivery semantics:** OMS delivers messages **at least once**. Messages can be duplicated and can arrive out of order. Your consumer must be able to process messages **concurrently**.
6. Use each message's `sentAt` as "now" when you evaluate cutoffs. This keeps results deterministic.

### What to build (.NET 10, C#)

1. **Intake consumer:** reads messages, makes the accept or reject decision, persists the order and its decision, and keeps an accurate committed load (how many orders and items have been accepted) per store and date. Publish a decision event (`OrderAccepted` or `OrderRejected`) to an output channel of your choice: an in-memory bus, a file, or the Azure Service Bus emulator. A Function (isolated worker), a hosted `BackgroundService`, or similar are all acceptable.
2. **Read API (ASP.NET Core):** `GET /stores/{storeId}/capacity/{date}` returns the resolved capacity, where it came from (base, override or shut-off), committed load, remaining capacity, and each carrier's cutoff and staging deadline in both local time and UTC.
3. **Tests** that cover the rules you consider highest risk.
4. *(Optional bonus, only if you have time)* A small Blazor page showing committed versus capacity for a store. A missing UI does not count against you.

You may use any persistence (in-memory, SQLite, Cosmos DB emulator, and so on). Explain your choice.

### Ambiguity is intentional

Some situations are **not** fully specified, just as they wouldn't be in real requirements. Make a reasonable decision for each one, then **document the assumption** and what you would ask the product owner. Examples you may run into:
- partial acceptance
- updates to orders you haven't seen yet
- what "late" means
- invalid messages

### Deliverables

1. Source code in a Git repository (zip or link), with a meaningful commit history.
2. `README.md` containing:
   - how to run it and how to run the tests
   - the outcome of every message in `order-messages.json` (a table is fine)
   - **Design notes (2 pages maximum, bullet points are fine)** covering:
     - your **assumptions and open questions** for the product owner
     - your **key design decisions and trade-offs**
     - an **Azure target architecture**. You do **not** need to deploy to Azure. For each major choice (messaging, data store, compute, and how decisions are published), give one sentence on **why it fits this problem** and **one alternative you rejected**.
3. **AI artifacts:** any instruction or context files (for example `copilot-instructions.md` or `AGENTS.md`), key prompts, and a short note on where AI helped, where it was wrong, and how you verified its output.

### Next step

In the follow-up interview you will walk us through the solution, extend it live (screen share, with AI tools allowed), and discuss how it would run in production.
