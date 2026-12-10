# Provider plugin SDK

Backend modules implement `PipelineBuilder.PluginSdk.IProviderPluginModule` and return one or more `IProviderPluginKind` instances. Each kind has its own ID, config version, static schema and capabilities; it implements the row-source interface and may additionally implement the Start and/or Stop adapter interfaces. A module with an empty `Kinds` list is a non-user-facing foundation module and can expose shared runtime contracts through its module implementation. The host initializes modules in dependency order, and module/kind contexts expose only declared required module dependencies.

The portable SDK has no reference to PipelineBuilder Application or Domain assemblies. Build a local NuGet package from the core checkout with:

```sh
dotnet pack backend/src/PipelineBuilder.PluginSdk/PipelineBuilder.PluginSdk.csproj --configuration Release --output artifacts/packages
```

An Extensions project can use `<PackageReference Include="PipelineBuilder.PluginSdk" Version="1.0.0" />` and restore from that local package directory (along with its normal package feeds), or from an internal feed after publication. No package publication is performed by this repository change. Extension projects should use a `PackageReference`, not a `ProjectReference` to the core checkout.

Each backend module is a separately versioned ZIP named `{moduleId}-{version}.zip`, containing a root `plugin.json` and its entry assembly. The manifest declares host/API compatibility, required module dependencies and provider kinds. Dependency versions use numeric bracket ranges such as `[1.0.0,2.0.0)`; a foundation module has an empty `kinds` array. The host resolves ordinary .NET assemblies from the regular release and does not isolate package dependencies.

Frontend kinds are registered at build time through a generic Vite glob in `frontend/src/plugins/register.ts`, which is imported before Blockly initializes. For an Extensions frontend release, stage each kind contribution at `frontend/src/plugins/kinds/<moduleId>/<kindId>.kind.ts` in the core checkout before running the normal `npm run build`. Each staged file default-exports a `ProviderPluginKindFrontend` (import the type from `../../../pipeline/providers`); several files may use the same module ID, while each kind ID remains unique within that module. A contribution supplies the block definition, label, static schema, config compiler/serializer, capabilities, and optional property editor. The build discovers and compiles all staged `*.kind.ts` files; no provider-specific import or runtime frontend loading is needed in core. A foundation module with no user-facing kinds stages no frontend files.
