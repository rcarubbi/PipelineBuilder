# Provider plugin SDK

Backend modules implement `PipelineBuilder.PluginSdk.IProviderPluginModule` and return one or more `IProviderPluginKind` instances. Each kind has its own ID, config version, static schema and capabilities; it implements the row-source interface and may additionally implement the Start and/or Stop adapter interfaces. A module with an empty `Kinds` list is a non-user-facing foundation module and can expose shared runtime contracts through its module implementation. The host initializes modules in dependency order, and module/kind contexts expose only declared required module dependencies.

The portable SDK has no reference to PipelineBuilder Application or Domain assemblies. Build a local NuGet package from the core checkout with:

```sh
dotnet pack backend/src/PipelineBuilder.PluginSdk/PipelineBuilder.PluginSdk.csproj --configuration Release --output artifacts/packages
```

An Extensions project can use `<PackageReference Include="PipelineBuilder.PluginSdk" Version="1.0.0" />` and restore from that local package directory (along with its normal package feeds), or from an internal feed after publication. No package publication is performed by this repository change. Extension projects should use a `PackageReference`, not a `ProjectReference` to the core checkout.

Each backend module is a separately versioned ZIP named `{moduleId}-{version}.zip`, containing a root `plugin.json` and its entry assembly. The manifest declares host/API compatibility, required module dependencies and provider kinds. Dependency versions use numeric bracket ranges such as `[1.0.0,2.0.0)`; a foundation module has an empty `kinds` array. The host resolves ordinary .NET assemblies from the regular release and does not isolate package dependencies.

Frontend kinds are compiled into the module ZIP and loaded from the backend at runtime. For each kind in the manifest, include `frontend/{kindId}.kind.js`; the bundle must be an IIFE whose global name is `PipelineBuilderPlugin_{moduleId}_{kindId}`, replacing dots and hyphens with underscores, and whose global value is a `ProviderPluginKindFrontend`. Externalize `react`; the host exposes its React instance as `window.React`, so a plugin must not bundle a second React copy. Bundle other imports and small assets into the module, or include supported static assets under `frontend/` and use relative URLs. Do not include source maps, credentials, or raw TypeScript. `scripts/build-provider-plugin.mjs` in the core frontend builds a staged contribution against the core frontend dependencies. The Extensions build stages source only in a temporary core directory, bundles it, then removes that temporary directory; plugin source and bundles remain in the Extensions repository/package, not the core project.

Provider Blockly blocks must use `input_value` sockets checked as `String` for runtime text values; do not define `field_input` text settings on provider blocks. The host passes `compileText(block)` as the third argument to the frontend kind's `compile(block, action, compileText)` method. Use it to serialize connected text expressions (including secrets) into plugin config. Secret values are resolved by the host only at execution/discovery time.

After placing ZIPs in the configured plugin directory, restart the backend to load backend assemblies. The frontend fetches the available kind list after sign-in and loads each bundle from that same directory through the authenticated backend endpoint; refresh the browser to see changes. Rebuilding the frontend container is not required. Frontend bundles run with the designer's same-origin privileges and must be treated as trusted code.
