using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using WoD.Sdk.Beta.Be.Messaging.Reliability;
using WoD.Sdk.Beta.Be.Messaging.Saga;
using WoD.Sdk.Beta.Be.Testing.Messaging;

namespace WoD.Sdk.Beta.Be.Messaging.Tests;

/// <summary>State for the machine that insists a payment's instance already exists.</summary>
public sealed class StrictOrderSagaState : SagaState;
