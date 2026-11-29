using System.Diagnostics.CodeAnalysis;
using Microsoft.AspNetCore.Mvc.Testing;

namespace AF0E.LogbookApi.UnitTests;

[CollectionDefinition(nameof(WebApplicationCollection), DisableParallelization = true)]
[SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix", Justification = "Defines an xUnit test collection.")]
[SuppressMessage("Maintainability", "CA1515:Consider making public types internal", Justification = "Discovered by the xUnit test runner.")]
public sealed class WebApplicationCollection : ICollectionFixture<WebApplicationFactory<Program>>;
