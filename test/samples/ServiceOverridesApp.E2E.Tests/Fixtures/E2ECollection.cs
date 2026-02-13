using Blazor.E2E.Testing.Infrastructure;
using Xunit;

namespace ServiceOverridesApp.E2E.Tests.Fixtures;

[CollectionDefinition(nameof(E2ECollection))]
public class E2ECollection : ICollectionFixture<ServerFixture<E2ETestAssembly>>;
