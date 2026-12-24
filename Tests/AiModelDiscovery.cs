using RevZ.Core.AI;

namespace RevZ.RegressionTests;

internal static class AiModelDiscovery
{
    public static void Run(Action<string, Action> test, Action<bool, string> assert)
    {
        test("Model discovery starts every provider once and combines catalogs in configuration order", () =>
        {
            var first = new FakeProvider("first");
            var second = new FakeProvider("second");
            var third = new FakeProvider("third");
            var client = Client(first, second, third);
            using var cancellation = new CancellationTokenSource();
            var fetch = client.FetchModelsAsync(cancellation.Token);
            try
            {
                assert(first.Calls == 1 && second.Calls == 1 && third.Calls == 1,
                    "Discovery waited for a provider before starting the others, or issued duplicate requests.");
                third.Complete("last");
                second.Complete("Middle", "middle");
                first.Complete("first", "another");
                var models = Await(fetch);
                assert(models.SequenceEqual(new[] { "first/first", "first/another", "second/Middle", "third/last" }),
                    "Completion order changed catalog order or retained case-insensitive duplicates.");
            }
            finally
            {
                cancellation.Cancel();
            }
        });

        test("Healthy catalogs are published while another provider is still pending", () =>
        {
            var slow = new FakeProvider("slow");
            var healthy = new FakeProvider("healthy");
            var reported = new TaskCompletionSource<IReadOnlyList<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var cancellation = new CancellationTokenSource();
            var fetch = Client(slow, healthy).FetchModelsAsync(cancellation.Token,
                new InlineProgress(models => reported.TrySetResult(models)));
            try
            {
                healthy.Complete("ready");
                var partial = Await(reported.Task);
                assert(partial.SequenceEqual(new[] { "healthy/ready" }) && !fetch.IsCompleted,
                    "The healthy catalog was held until all providers responded.");
                slow.Complete("later");
                assert(Await(fetch).SequenceEqual(new[] { "slow/later", "healthy/ready" }),
                    "The final catalog lost results from a later provider.");
            }
            finally
            {
                cancellation.Cancel();
            }
        });

        test("Discovery timeouts cancel requests and bound adapters that ignore cancellation", () =>
        {
            var cooperative = new FakeProvider("cooperative", observesCancellation: true, defaultModel: "cooperative/fallback");
            var stubborn = new FakeProvider("stubborn", defaultModel: "configured");
            var healthy = new FakeProvider("healthy");
            healthy.Complete("ready");
            var progress = new List<IReadOnlyList<string>>();
            var models = Await(Client(cooperative, stubborn, healthy).FetchModelsAsync(
                progress: new InlineProgress(progress.Add), providerTimeout: TimeSpan.FromMilliseconds(50)));
            assert(cooperative.Token.IsCancellationRequested && stubborn.Token.IsCancellationRequested,
                "A discovery timeout did not cancel its provider request.");
            assert(models.SequenceEqual(new[] { "cooperative/fallback", "stubborn/configured", "healthy/ready" }),
                "A timed-out provider hid healthy results or lost its configured model.");
            var reports = progress.Count;
            stubborn.Complete("too-late");
            assert(progress.Count == reports && !models.Contains("stubborn/too-late"),
                "A late adapter result mutated an already completed catalog.");
        });

        test("A synchronous provider failure does not stop discovery of other providers", () =>
        {
            var broken = new FakeProvider("broken", defaultModel: "configured") { Failure = new InvalidOperationException("offline") };
            var healthy = new FakeProvider("healthy");
            healthy.Complete("ready");
            var models = Await(Client(broken, healthy).FetchModelsAsync());
            assert(broken.Calls == 1 && healthy.Calls == 1
                && models.SequenceEqual(new[] { "broken/configured", "healthy/ready" }),
                "A failed adapter prevented another provider from being discovered.");
        });

        test("Caller cancellation is propagated even if providers ignore their token", () =>
        {
            var first = new FakeProvider("first", defaultModel: "fallback");
            var second = new FakeProvider("second");
            using var cancellation = new CancellationTokenSource();
            var fetch = Client(first, second).FetchModelsAsync(cancellation.Token);
            cancellation.Cancel();
            ExpectCancellation(fetch, assert);
            assert(first.Token.IsCancellationRequested && second.Token.IsCancellationRequested,
                "Cancelling discovery did not cancel all in-flight requests.");
            first.Complete("late");
            second.Complete("late");
        });

        test("Already-cancelled discovery starts no provider requests", () =>
        {
            var provider = new FakeProvider("unused");
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            ExpectCancellation(Client(provider).FetchModelsAsync(cancellation.Token), assert);
            assert(provider.Calls == 0, "A cancelled fetch still sent a provider request.");
        });

        test("A pending discovery uses its original providers and selected-model fallback", () =>
        {
            var provider = new FakeProvider("original");
            var client = new AiClient(new AiConfig { Model = "original/manual" }, [provider]);
            var fetch = client.FetchModelsAsync();
            client.UpdateConfiguration(new AiConfig());
            client.Model = "replacement/selected";
            provider.Complete();
            assert(Await(fetch).SequenceEqual(new[] { "original/manual" }),
                "An in-flight fetch mixed old provider results with a newer configuration.");
        });

        test("Empty provider sets return an empty model catalog", () =>
        {
            assert(Await(Client().FetchModelsAsync()).Count == 0, "An empty provider catalog did not complete.");
        });

        test("Discovery rejects an unbounded or non-positive timeout", () =>
        {
            foreach (var timeout in new[] { TimeSpan.Zero, Timeout.InfiniteTimeSpan, TimeSpan.MaxValue })
            {
                try
                {
                    Await(Client().FetchModelsAsync(providerTimeout: timeout));
                    assert(false, "An invalid provider timeout was accepted.");
                }
                catch (ArgumentOutOfRangeException)
                {
                }
            }
        });
    }

    private static AiClient Client(params IAiProviderAdapter[] providers) => new(new AiConfig(), providers);

    private static T Await<T>(Task<T> task) => task.WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();

    private static void ExpectCancellation(Task<IReadOnlyList<string>> task, Action<bool, string> assert)
    {
        try
        {
            Await(task);
            assert(false, "Caller cancellation returned a fallback instead of propagating cancellation.");
        }
        catch (OperationCanceledException)
        {
        }
    }

    private sealed class InlineProgress(Action<IReadOnlyList<string>> report) : IProgress<IReadOnlyList<string>>
    {
        public void Report(IReadOnlyList<string> value) => report(value);
    }

    private sealed class FakeProvider : IAiProviderAdapter
    {
        private readonly TaskCompletionSource<IReadOnlyList<AiModel>> _response = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly bool _observesCancellation;

        public AiProviderDefinition Definition { get; }
        public int Calls { get; private set; }
        public CancellationToken Token { get; private set; }
        public Exception? Failure { get; init; }

        public FakeProvider(string id, bool observesCancellation = false, string? defaultModel = null)
        {
            _observesCancellation = observesCancellation;
            Definition = new AiProviderDefinition { Id = id, Name = id, BaseUrl = "http://unused.invalid", DefaultModel = defaultModel };
        }

        public Task<IReadOnlyList<AiModel>> DiscoverModelsAsync(CancellationToken cancellationToken = default)
        {
            Calls++;
            Token = cancellationToken;
            if (Failure != null)
                throw Failure;
            return _observesCancellation ? _response.Task.WaitAsync(cancellationToken) : _response.Task;
        }

        public void Complete(params string[] models) => _response.TrySetResult(models.Select(id => new AiModel
        {
            Id = id, ProviderId = Definition.Id, ProviderName = Definition.Name
        }).ToArray());

        public Task<AiCompletionResult> CompleteAsync(IReadOnlyList<AiMessage> messages, string model,
            IReadOnlyList<object> tools, Action<AiActivity>? activityReported = null,
            CancellationToken cancellationToken = default, string? reasoningEffort = null) => throw new NotSupportedException();
    }
}
