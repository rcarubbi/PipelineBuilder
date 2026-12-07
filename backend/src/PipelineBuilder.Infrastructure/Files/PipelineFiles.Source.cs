using System.Diagnostics;
using PipelineBuilder.Domain.Pipelines;

namespace PipelineBuilder.Infrastructure.Files;

public sealed partial class PipelineFiles
{
    private async IAsyncEnumerable<PipelineRow> ReadSource(PipelineStep input, string? inputPath,
        RabbitMqInputSession? rabbitInput, RunState state, Action onStart, Func<CancellationToken, Task<bool>> isCancelled,
        Func<CancellationToken, Task<bool>>? isStopRequested,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token)
    {
        onStart();
        var inputProvider = input.ConnectedProvider;
        var readStep = input as ReadStep;
        var schema = (inputProvider as IProviderSchema)?.Schema ?? [];
        var rowsReadByStep = 0L;
        var batchNumber = 1L;
        var batchCount = 0;
        long batchStarted = 0;
        List<Func<CancellationToken, Task>> batchSettlements = [];
        using var sourceCancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        async IAsyncEnumerable<InputRow> ReadRows([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken readToken)
        {
            if (inputProvider is MessageDataProvider)
            {
                await foreach (var delivery in rabbitInput!.Read(readStep!.EffectiveCriteria.IsContinuous, readToken, logger))
                    yield return new(delivery.Values, delivery.Settle, delivery.Rejected);
                yield break;
            }
            var source = inputProvider is null
                ? PipelineInputReader.Read(input, inputPath, apiClient, postgresResilience, readToken)
                : PipelineInputReader.Read(inputProvider, inputPath, apiClient, postgresResilience, readToken);
            await foreach (var row in source) yield return new(row);
        }
        var acceptedRows = new Queue<Dictionary<string, object?>>();
        await using var enumerator = ReadRows(sourceCancellation.Token).GetAsyncEnumerator(sourceCancellation.Token);
        Task<bool>? pending = null;
        try
        {
            while (true)
            {
                if (readStep is { BatchSize: > 0 } && batchCount > 0 &&
                    Stopwatch.GetElapsedTime(batchStarted) >= TimeSpan.FromMilliseconds(readStep.MaxBatchIntervalMilliseconds))
                {
                    while (acceptedRows.TryDequeue(out var timedRow))
                        yield return new(timedRow, state.Read, batchNumber);
                    yield return CreateBoundary();
                    batchCount = 0;
                    continue;
                }
                pending ??= enumerator.MoveNextAsync().AsTask();
                if (!pending.IsCompleted)
                {
                    var remaining = readStep is { BatchSize: > 0 } && batchCount > 0
                        ? TimeSpan.FromMilliseconds(readStep.MaxBatchIntervalMilliseconds) - Stopwatch.GetElapsedTime(batchStarted)
                        : Timeout.InfiniteTimeSpan;
                    // shortcut: poll run controls every 250 ms; use run-scoped notifications if lower stop latency is needed.
                    var wait = remaining;
                    if (isStopRequested is not null &&
                        (remaining == Timeout.InfiniteTimeSpan || remaining > TimeSpan.FromMilliseconds(250)))
                        wait = TimeSpan.FromMilliseconds(250);
                    if (wait != Timeout.InfiniteTimeSpan &&
                        (wait <= TimeSpan.Zero || await Task.WhenAny(pending, Task.Delay(wait, token)) != pending))
                    {
                        token.ThrowIfCancellationRequested();
                        if (await isCancelled(token)) throw new OperationCanceledException("Run interrupted.", token);
                        if (isStopRequested is not null && await isStopRequested(token)) break;
                        if (readStep is { BatchSize: > 0 } && batchCount > 0 &&
                            Stopwatch.GetElapsedTime(batchStarted) >= TimeSpan.FromMilliseconds(readStep.MaxBatchIntervalMilliseconds))
                        {
                            while (acceptedRows.TryDequeue(out var timedRow))
                                yield return new(timedRow, state.Read, batchNumber);
                            yield return CreateBoundary();
                            batchCount = 0;
                        }
                        continue;
                    }
                }
                var moved = await pending;
                pending = null;
                if (!moved) break;
                var inputRow = enumerator.Current;
                token.ThrowIfCancellationRequested();
                var row = inputRow.Values;
                if (readStep is null)
                {
                    state.Read++;
                    if (state.Read % BatchSize == 0 && await isCancelled(token))
                        throw new OperationCanceledException("Run cancelled.");
                    yield return new(row!, state.Read, batchNumber);
                    continue;
                }
                rowsReadByStep++;
                state.Read++;
                if (batchCount == 0) batchStarted = Stopwatch.GetTimestamp();
                batchCount++;
                if (inputRow.Settle is not null) batchSettlements.Add(inputRow.Settle);
                if (inputRow.Rejected) state.Rejected++;
                // Until semantics: the first row that satisfies the criteria is the stopping record and is not emitted.
                var stops = !inputRow.Rejected &&
                    readStep.EffectiveCriteria.Stops(row!, schema, stopRequested: false);
                if (!stops && !inputRow.Rejected)
                    acceptedRows.Enqueue(row!);
                if (readStep.BatchSize == 0 || batchCount == readStep.BatchSize || stops)
                {
                    while (acceptedRows.TryDequeue(out var acceptedRow))
                        yield return new(acceptedRow, state.Read, batchNumber);
                    if (readStep.BatchSize > 0)
                    {
                        yield return CreateBoundary();
                        if (await isCancelled(token)) throw new OperationCanceledException("Run cancelled.", token);
                    }
                    batchCount = 0;
                }
                if (stops) break;
                if (readStep.BatchSize > 0 && batchCount == 0 &&
                    isStopRequested is not null && await isStopRequested(token)) break;
                if (readStep.BatchSize == 0 && rowsReadByStep % 1024 == 0)
                {
                    if (await isCancelled(token)) throw new OperationCanceledException("Run interrupted.", token);
                    if (isStopRequested is not null && await isStopRequested(token)) break;
                }
                if (readStep.MaxRecords is { } maxRecords && rowsReadByStep >= maxRecords)
                    break;
            }
        }
        finally
        {
            if (pending is not null)
            {
                await sourceCancellation.CancelAsync();
                try { await pending; }
                catch (OperationCanceledException) when (sourceCancellation.IsCancellationRequested)
                {
                    // The outstanding read was canceled before disposing its enumerator.
                }
            }
        }
        if (readStep is not null)
        {
            while (acceptedRows.TryDequeue(out var acceptedRow))
            {
                yield return new(acceptedRow, state.Read, batchNumber);
            }
            if (batchCount > 0 || batchSettlements.Count > 0)
                yield return CreateBoundary();
        }

        PipelineRow CreateBoundary()
        {
            var settlements = batchSettlements.ToArray();
            batchSettlements.Clear();
            var boundaryBatch = batchNumber++;
            return PipelineRow.Boundary(boundaryBatch, async ackToken =>
            {
                foreach (var settle in settlements) await settle(ackToken);
            });
        }
    }
}
