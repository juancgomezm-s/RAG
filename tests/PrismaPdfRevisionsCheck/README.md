# PDF catalog revision regression

This test exercises the PDF catalog selector with two synthetic figure reports. It does not process a PDF, start a browser, run a model, or use a live library.

Build prerequisites: .NET SDK from global.json and the local OmniIk native runtime assets currently required by the solution build. The test never executes those assets.

    dotnet run --project tests/PrismaPdfRevisionsCheck -c Release -- tests/PrismaPdfRevisionsCheck/fixtures/v1.figures.json tests/PrismaPdfRevisionsCheck/fixtures/v2.figures.json prisma-result.json

The test covers vertical title selection, logo exclusion, ambiguity, short and unrelated queries, normal horizontal headings, and the correct physical page and image after revision.
