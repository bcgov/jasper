[![License](https://img.shields.io/badge/License-Apache%202.0-blue.svg)](LICENSE)
![Lifecycle:Stable](https://img.shields.io/badge/Lifecycle-Stable-97ca00)

# JASPER

This repository contains the code for the **JASPER** application.

## Running in Docker

Refer to [Running the Application on Docker](./docker/README.md) to details.

## High Level Architecture

The architecture diagrams for JASPER can be found here; [JASPER - Architecture Diagrams](https://jag.gov.bc.ca/wiki/display/JASPER/Architecture+Diagrams)

### API Documentation

For high level View API documentation refer to the diagram above. For details, refer to the [router](./web/src/router/index.ts) and [view components](./web/src/components/) source code.

For backend API documentation refer to the Swagger API documentation page available at the `api/` endpoint of the running application. For example, if you are running the application locally in docker, the Swagger page can be found at https://localhost:8080/jasper/api/. Refer to [Running in Docker](#running-in-docker) section for details.

`GET /api/order-term-templates` requires `USE_FAMILY_DESK_ORDER_EDITOR`, initially assigned only to the Developer role. The endpoint returns the original formatted terms in natural term-code order, with both availability dates inclusive in BC business time.

Startup seeds `order_term_templates` only if it is empty; it does not repair or update a populated collection. For a first rollout against an empty collection, start a single API instance before scaling out: simultaneous startup seeders can both see an empty collection and insert the initial dataset.

`PATCH /api/orders/{id}/review` accepts optional `deskOrderDetails` for unsigned Provincial Court Family Desk Orders (`PFM`). The assigned judge must have `USE_FAMILY_DESK_ORDER_EDITOR`, the status must be `OrderMade`, and the request must not include signed or supporting document data. Omit `deskOrderDetails` (or send `null`) to use the existing document review workflows.

In the Review Application dialog, judges with this permission use the structured editor instead of uploading a Word document for an unsigned `PFM` order. Signed orders continue through the PDF workflow.

Send plain text in `comments`, `deskOrderDetails.reasons`, `deskOrderDetails.directions`, and each string in `deskOrderDetails.orderTerms`. Sections may be omitted and the terms array may be empty, but supplied terms cannot be blank. JASPER prepares the text for CSO before accepting the review and sequences terms in array order. Set `deskOrderDetails.isClerkToSign` for Rule 169 designation.

The structured review MongoDB round-trip test is opt-in. Set `JASPER_STRUCTURED_ORDER_TEST_MONGO_PORT` to the port of a dedicated loopback test MongoDB instance before running `StructuredOrderMongoTests`. The test creates and drops its own uniquely named database.

### Sharing Code with the Court Viewer

Refer to [Sharing Code Changes Between JASPER and the Court Viewer](./doc/sharing-changes-with-cv.md) for details on making the decision on when and how to share code between JASPER and the Court Viewer.

## Getting Help or Reporting an Issue

To report bugs/issues/feature requests, please file an [issue](../../issues).

## How to Contribute

If you would like to contribute, please see our [CONTRIBUTING](./CONTRIBUTING.md) guidelines.

Please note that this project is released with a [Contributor Code of Conduct](./CODE_OF_CONDUCT.md).
By participating in this project you agree to abide by its terms.
