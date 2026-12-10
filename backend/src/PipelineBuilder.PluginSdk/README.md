# PipelineBuilder Plugin SDK

This package contains only the versioned contracts for trusted backend provider modules. It has no reference to PipelineBuilder Application or Domain assemblies.

- A module implements `IProviderPluginModule` and may expose multiple `IProviderPluginKind` instances.
- Each kind owns its configuration migration/validation and static schema. It implements `IProviderRowSourcePlugin`; Start and Stop are independent optional interfaces.
- A foundation module returns an empty `Kinds` collection and can expose shared runtime contracts through its module implementation. The host initializes modules in dependency order; module and provider contexts expose only declared required module dependencies.
- HTTP and non-HTTP outbound connections must use the host clients/policy in the provided context.

The host reads a root `plugin.json` from a versioned ZIP and loads the entry assembly at startup. See `docs/provider-plugin-sdk.md` in the core repository for the manifest shape and local package command.
