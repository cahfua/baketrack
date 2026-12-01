# BakeTrack Sprint 3 Integration Test Plan

Owner: Celestine Ahfua — Group 4

## Scope and environment

Scope:
- Admin ingredient-waste entry
- Stock deductions and inventory transaction history
- Waste service authorization
- Production integration
- Search and filter regression

Environment: Local development application with PostgreSQL.
Branch: feature/waste-entry
Merge status: Not yet confirmed merged.
Test version: Local working changes on feature/waste-entry.

Manual checks use local QA records.
Automated tests use the separate local baketrack_tests database.

## Waste test data and confirmed results

Ingredient: QA Waste Flour
Unit: kg
Minimum stock: 1 kg
Expiry date: Blank

Confirmed sequence:
1. Created the ingredient with 0 kg stock.
2. Recorded a 5 kg delivery: stock became 5 kg.
3. Recorded 0.5 kg waste: stock became 4.5 kg.
4. Invalid submissions and cancellation left stock and history unchanged.
5. Recorded 4.5 kg waste: stock became exactly 0 kg.
6. Confirmed stock and history persisted after restarting the app.
7. Confirmed the ingredient appeared in dashboard low-stock alerts.
8. Recorded a 1 kg delivery: stock became 1 kg.
9. Entered 0.1 kg waste and rapidly double-clicked Record Waste.
10. Confirmed stock became 0.9 kg and exactly one new Waste entry appeared.

Final confirmed stock: 0.9 kg.

Final confirmed history contains five entries:
- Restock: +5 kg
- Waste: -0.5 kg
- Waste: -4.5 kg
- Restock: +1 kg
- Waste: -0.1 kg

Waste entries show UTC timestamps and Bakery Admin attribution.

## Manual waste test results

| ID | Test | Expected result | Status |
| --- | --- | --- | --- |
| W01 | Admin records 0.5 kg waste from 5 kg | Stock becomes 4.5 kg; one Waste entry of -0.5 kg with UTC timestamp and Admin attribution | Passed |
| W02 | Submit without an ingredient and with blank quantity | Validation shown; no stock or history change | Passed |
| W03 | Submit 0, -1, and 0.0001 kg | Each rejected; no stock or history change | Passed |
| W04 | Submit 0.1234 kg | Rejected; no stock or history change | Passed |
| W05 | With 4.5 kg available, submit 5 kg | Rejected; stock remains 4.5 kg; no new transaction | Passed |
| W06 | Select ingredient, enter 1 kg, then Cancel | Selection and quantity clear; no stock or history change | Passed |
| W07 | Record all remaining 4.5 kg as waste | Stock becomes exactly 0; one Waste entry of -4.5 kg | Passed |
| W08 | Refresh and restart the app after W07 | Stock remains 0 kg and all three history entries persist | Passed |
| W09 | As Staff, open /waste directly | Waste-entry form inaccessible | Passed |
| W10 | Signed out, open /waste directly | Authentication required; waste-entry form inaccessible | Passed |
| W11 | From 1 kg stock, enter 0.1 kg waste and rapidly double-click Record Waste | Stock becomes 0.9 kg; exactly one new Waste entry of -0.1 kg | Passed |
| W12 | Reload dashboard after stock reaches 0 kg | QA Waste Flour appears in low-stock alerts | Passed |

Manual waste summary: 12 passed; 0 failed; 0 not run.

W11 actual result:
After a 1 kg delivery, rapidly double-clicking Record Waste with
0.1 kg entered left 0.9 kg stock and created exactly one new
-0.1 kg Waste transaction. Five history entries were present in total.

W11 verifies the observed rapid-click scenario. It does not establish
protection against every possible duplicate request.

No defects were observed in the executed waste scenarios.

## Automated regression and authorization tests

Application build: Passed, with one existing Login.razor warning.

Latest automated test suite:
- Database: Separate local baketrack_tests database
- Total: 75
- Passed: 75
- Failed: 0
- Skipped: 0

Five new direct WasteService authorization cases passed:

| Case | Expected and verified result |
| --- | --- |
| Active Admin | Waste accepted; correct stock deduction, transaction reason, timestamp, and user attribution |
| Staff with an Admin claim | Rejected based on current database role; stock and history unchanged |
| Inactive Admin | Rejected; stock and history unchanged |
| Nonexistent user | Rejected; stock and history unchanged |
| Signed-out user | Rejected; stock and history unchanged |

Existing stock-service regression tests also passed.

Manual page-access checks and direct service authorization checks
provide separate evidence.

## Prepared production integration scenarios

These scenarios have not been executed because the inspected
production page is still a placeholder.

The following test data is prepared as instructions. Creating and
executing these production scenarios remains pending.

Use separate ingredients so waste tests do not affect calculations:

| Field | QA Production Flour | QA Production Sugar |
| --- | --- | --- |
| Unit | kg | kg |
| Initial quantity when created | 0 | 0 |
| Minimum stock | 1 | 1 |
| Expiry date | Blank | Blank |
| Delivery quantity | 10 | 4 |
| Expected stock after delivery | 10 kg | 4 kg |

Create this product:

| Field | Value |
| --- | --- |
| Name | QA Integration Bread |
| Category | Bread |
| Batch yield | 10 finished units |
| Unit price | 2.50 |
| Description | Local Sprint 3 integration test product |
| Recipe flour | QA Production Flour: 0.5 kg per batch |
| Recipe sugar | QA Production Sugar: 0.2 kg per batch |

Before execution, record:
- Starting ingredient stock
- Starting finished-product stock
- Production records
- Inventory history counts
- Signed-in account and role
- Production date
- Tested code version

For the dashboard scenario, use today's UTC production date.

Execute P01, P02, and P03 in sequence. Record fresh starting quantities
for any other scenario that could change stock.

| ID | Test | Expected result | Status |
| --- | --- | --- | --- |
| P01 | Preview 3 whole batches | Requires 1.5 kg flour and 0.6 kg sugar; yields 30 units; no saved changes | Blocked: production workflow unavailable |
| P02 | Record 3 batches | Flour becomes 8.5 kg; sugar becomes 3.4 kg; finished stock increases by 30; production and deductions identify the user | Blocked: production workflow unavailable |
| P03 | After P02, attempt 18 batches | Requires 9 kg flour and 3.6 kg sugar; rejected; stock, production records, and history unchanged | Blocked: production workflow unavailable |
| P04 | Submit zero, negative, and fractional batches | Rejected without saved changes | Blocked: production workflow unavailable |
| P05 | Enter production values, then Cancel | No stock, production, or history changes | Blocked: production workflow unavailable |
| P06 | Refresh and restart after successful production | Production, deductions, and finished stock persist | Blocked: production workflow unavailable |
| P07 | Check dashboard after P02 with today's UTC production date | Today's production total increases by 30 units compared with the recorded baseline | Blocked: production workflow unavailable |
| P08 | Execute an allowed production workflow as Staff using recorded starting quantities | Correct permissions, calculations, and Staff attribution | Blocked: production workflow unavailable |
| P09 | Compare production and inventory history after P02 | Product, batches, quantities, timestamps, and user agree | Blocked: production workflow unavailable |

Insufficient-stock rejection does not alone prove rollback after a
failure partway through saving. Coordinate a controlled rollback
test with Group 2.

## Search and filter regression

| ID | Test | Expected result | Status |
| --- | --- | --- | --- |
| F01 | Product-name search with matching and nonmatching text | Correct matches or empty state | Passed |
| F02 | Product category combined with name search | Both conditions apply correctly | Not run |
| F03 | Clear product search and category filters together | Full product list returns | Not run |
| F04 | Ingredient name, stock-status, and expiry filters individually and combined | Correct matching ingredients | Awaiting feature verification |
| F05 | Reset ingredient filters | Full ingredient list returns | Awaiting feature verification |

Product search clearing and selecting the matching Bread category
were checked individually and passed.

Combined filters and combined reset behavior remain untested.

## Additional product regression evidence

Admin checks passed:
- Create product with a recipe
- View recipe details
- Retain product after page refresh
- Update product price and recipe quantity
- Cancel edits without saving changes
- Reject recipe quantity 0
- Reject recipe quantity 0.0001
- Preserve saved 0.75 kg recipe quantity after rejected updates
- Create recipe without deducting ingredient stock

Test QA Bread was subsequently deleted as Admin.

Staff checks passed using a remaining test product:
- View product and recipe
- Open Edit, make a temporary change, then Cancel
- Confirm cancellation preserves saved values

Staff controls observed:
- Add Product: Visible
- Edit: Visible
- View: Visible
- Delete: Hidden

Staff product saving and direct product-delete request authorization
were not verified by these checks.

## Defect log

No defects were observed in the executed waste scenarios.

For each new defect, record:
- Test ID and tested code version
- Account role
- Steps and test data
- Expected and actual result
- Evidence
- Assigned owner
- Fix commit or pull request
- Retest result

## Completion summary

Completed:
- Admin ingredient-waste entry implementation
- Reuse of existing StockService waste deduction and transaction logic
- Active-Admin authorization in WasteService
- All 12 planned manual waste scenarios
- Five direct automated WasteService authorization cases
- Full automated regression run: 75 passed, 0 failed, 0 skipped
- Preparation of production integration scenarios and expected calculations

Remaining:
- Review, commit, push, and submit the waste-entry changes for team review
- Execute remaining search/filter scenarios when available
- Create the prepared production test data when ready to execute
- Execute production integration tests when the workflow is available
- Document and retest any defects found during later integration testing

The waste workflow has passed its planned local checks.
Full production integration testing remains blocked.

Do not mark unexecuted or blocked scenarios as passed.