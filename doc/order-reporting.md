# Order reporting lookups

The Search Orders view loads these static collections independently. Each GET returns a `LookupCode` array with `code`, `shortDesc`, and `longDesc`. The codes use the existing provider authentication policy for `/api/codes`.

| Route | Source |
| --- | --- |
| `/api/codes/orders/types` | Reporting codes and labels from `CourtListTypeDescriptor` |
| `/api/codes/orders/priorities` | `PriorityTypeDescriptor` and the `OrderSearchRequest.NoPriority` search criterion |
| `/api/codes/orders/statuses` | `OrderStatus` enum names |
| `/api/codes/orders/submit-statuses` | `SubmitStatus` enum names |

`GET /api/orders/search/judges` requires `SEARCH_ORDERS` and returns `{ "assignedJudges": [{ "judgeId": 123, "displayName": "Judge Name" }] }`. Assigned judge membership comes from persisted orders, including historical and inactive judges. The display name comes from PCSS when the judge ID matches a `PersonId` with a name. The latest nonblank stored name is the fallback.

The static responses supply dropdown options and on-screen result descriptions. If a lookup fails, the other filters and unrestricted search are available. Results show raw codes when no description is available and leave missing values blank. An unrestricted priority criterion includes all priorities. `NoPriority` selects orders with a missing, null, or empty stored priority.

CSV export uses the same descriptions as the on-screen results for Type, Priority, Status, and Submit Status. Unknown stored values appear in their raw form with CSV formula protection applied where needed. Missing values, including priority, appear as blank cells. The search API accepts page sizes from 1 through 100 and defaults to 50. CSV export includes all matching records.

On the administrative details page, users with `REASSIGN_ORDERS` can see the reassignment controls. Both Status and Submit Status must be `Pending`; otherwise the controls are disabled and the page explains which checks failed.

## Administrative order deletion

`DELETE /api/orders/admin/{id}` requires the existing provider authentication and `DELETE_ORDERS`. Send only the order's MongoDB ID in the path. The endpoint returns `204 No Content` after deleting the order, `400` for an invalid ID, or `404` if no order exists. A persistence failure is a server error, not a successful deletion. An authorized administrator can delete an order in any state. Only the JASPER order record and its embedded data are removed; external records are not changed.

The administrative details page also requires `VIEW_ORDER_ADMIN_DETAILS`. After confirmation and successful deletion, it shows **Order deleted** and retains subdued details in the current tab. **Close tab** attempts to close that tab; if the browser blocks it, close the tab manually. Refreshing the deleted order shows **Order not found**. The original search tab does not refresh automatically.
