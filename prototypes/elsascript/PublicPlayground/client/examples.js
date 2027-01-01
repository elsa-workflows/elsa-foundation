export const examples = [
  {
    title: "Order approval",
    lesson: "Decisions and human tasks",
    inputs: { amount: "750" },
    tip: "Orders over 500 need a manager. Try 750, then 250.",
    source: `import { requestApproval } from "HumanTasks"

workflow ReviewOrder(amount: Int): String {
    if (amount > 500) {
        const review = requestApproval({
            title: "Review this order",
            assignee: "manager"
        })
        return review.action
    } else {
        return "Auto-approved"
    }
}`,
  },
  {
    title: "A personal welcome",
    lesson: "Text and functions",
    inputs: { name: "  Alex " },
    tip: "Try a blank name, then replace upper with lower. Use suggestions to import it.",
    source: `import { trim, upper } from "Text"

workflow Welcome(name: String): String {
    const guest = trim(name)
    if (guest == "") return "Hello, stranger!"
    return "Welcome, " + upper(guest) + "!"
}`,
  },
  {
    title: "Delivery reminder",
    lesson: "Timers and messages",
    inputs: { order: "P-102" },
    tip: "Run it to skip two days. Look in the log for both messages. Change 2d to 5m and run again.",
    source: `import { sendEmail, postMessage } from "Messages"
import { shipOrder } from "Shipping"

workflow FollowUp(order: String): String {
    const tracking = shipOrder(order)
    const email = sendEmail({
        to: "customer@example.com",
        subject: "On the way! " + tracking
    })
    delay(2d)
    return postMessage({
        channel: "delivery",
        text: "Check delivery of " + tracking
    })
}`,
  },
  {
    title: "Check the warehouse",
    lesson: "Parallel work and inventory",
    inputs: { units: "8" },
    tip: "Expand CheckStock to see both checks in parallel. In Designer, add CheckStock and use its motors output as the units for Reserve Stock.",
    source: `import { stockOnHand, reserveStock } from "Plant"

workflow ReserveParts(units: Int): String {
    const { frames, motors } = CheckStock()
    sequence "Check quantities" {
        if (units < 1) return "Invalid quantity"
        if (frames < units) return "Need frames"
        if (motors < units) return "Need motors"
    }
    ReserveBoth(units)
    return "Parts reserved"
}

export activity CheckStock(): { frames: Int, motors: Int } {
    return parallel {
        frames: stockOnHand("frame"),
        motors: stockOnHand("motor")
    }
}

activity ReserveBoth(units: Int) {
    const frame = reserveStock({ part: "frame", units })
    const motor = reserveStock({ part: "motor", units })
}`,
  },
  {
    title: "Busy supplier",
    lesson: "Retries and recovery",
    inputs: { order: "P-102" },
    tip: "The supplier refuses the first attempt. Enter outage as the order to see the fallback after three tries.",
    source: `import { placeOrder } from "Plant"
import { retry } from "Resilience"

workflow Purchase(order: String): String {
    retry({ attempts: 3, delay: 10s }) {
        const ok = placeOrder({
            order, units: 6, supplier: "West"
        })
        if (!ok) {
            throw {
                code: "Busy", message: "No capacity",
                causes: [{ path: "West", code: "Busy", message: "Try later" }]
            }
        }
    } exhausted {
        return "Call purchasing"
    }
    return "Order confirmed"
}`,
  },
  {
    title: "Customer credit",
    lesson: "Records and child workflows",
    inputs: { id: "ada", units: "10" },
    tip: "Try sam or an unknown ID. The child workflow calculates a quote, then the parent checks credit and saves the outcome.",
    source: `import { lookupCustomer } from "Customers"
import { quoteShipping } from "Shipping"
import { saveRecord, readRecord } from "Records"

@id("checkout")
workflow Checkout(id: String, units: Int): String {
    const customer = lookupCustomer(id)
    const cost = Quote(units)
    if (cost > customer.credit) return "Credit review"
    const saved = saveRecord({
        key: id, value: customer.name + " confirmed"
    })
    return readRecord(id)
}

workflow Quote(units: Int): Int {
    const shipping = quoteShipping({ units, express: true })
    return units * 30 + shipping
}`,
  },
]
