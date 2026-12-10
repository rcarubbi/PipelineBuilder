# PipelineBuilder

PipelineBuilder lets operators design, save, and run data pipelines.

## Language

**Pipeline draft**:
The working copy of a pipeline in the designer. It can start from a saved revision, a template, or a blank pipeline, and edits can remain unsaved.

**Saved revision**:
A persisted version of a pipeline. It is the baseline for deciding whether an existing pipeline draft has unsaved changes.

**Data provider**:
A file, HTTP endpoint, PostgreSQL connection, or message broker configured for a pipeline action. A data provider can be a source for Read, a reference for Join or Lookup, or a destination for Write, depending on its type.

**Provider module**:
A versioned extension that contributes one or more **Provider kinds**, or shared runtime support without user-facing kinds.

**Provider kind**:
A data-provider kind contributed by a **Provider module** and available as a block in the designer. A kind supplies a row source and may also provide Start or Stop triggers.

**Plugin configuration**:
Settings owned by a **Provider module** for one **Provider kind** block instance, stored opaquely with that kind's configuration version.

**Finite source**:
A source with a natural end of input, such as a file reaching EOF or a database query exhausting its results.

**Read criteria**:
The single stopping condition of a Read, written as “Read until {criteria}”. It can be a row predicate, end of input, manual stop, or a logical combination. OR can combine different conditions; AND combines conditions of one kind, and NOT applies to row conditions. When a row condition makes the criteria true, that row is the stopping record and is not emitted. Manual stop is valid only for messaging providers such as RabbitMQ; end of input for RabbitMQ means the queue stayed empty for its idle timeout.

**Batch**:
A bounded group of input records whose boundary determines when downstream work can finish and commit.

**Running aggregation**:
One current result per group, updated as each batch completes and reset when a new run starts.

**Pipeline document**:
The pipeline's name, executable definition, designer workspace, environments, and triggers, saved or exchanged together.

**Pipeline secret**:
A credential value managed for one environment of a pipeline and referenced by name in a provider's connection settings.

**Secret reference**:
A provider-setting placeholder such as `${secret.PASSWORD}` that identifies a **Pipeline secret** without storing its value in the **Pipeline document**.

**Run admission**:
The decision to queue an execution of a saved pipeline revision for an environment. It captures a run snapshot and applies replay rules, when applicable.

**Queued cancellation**:
A request to prevent a queued run from starting. It does not abort active work.

**Graceful stop**:
A request for an active run to stop taking new input, finish accepted work, and end as Stopped if that work succeeds.

**Run interruption**:
An unexpected loss of a run's required control subscription. The run stops executing and ends as Interrupted after its active work exits.

**Managed run output**:
A downloadable file or file part produced by a pipeline run and available after that output commits.
