import { registerProviderKind, type ProviderPluginKindFrontend } from '../pipeline/providers';

const contributions = import.meta.glob<ProviderPluginKindFrontend>('./kinds/**/*.kind.ts', {
  eager: true,
  import: 'default',
});

for (const kind of Object.values(contributions)) registerProviderKind(kind);
