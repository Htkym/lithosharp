import { resolveCli, type CliCommand, type ResolveOptions } from './cliResolver.js';

export async function resolveLanguageServerCommand(
  options: ResolveOptions,
  override: string,
): Promise<CliCommand | undefined> {
  if (!options.isTrusted) return undefined;
  const explicit = override.trim();
  if (explicit) return { command: /\.dll$/i.test(explicit) ? ['dotnet', explicit] : [explicit], cwd: undefined };
  const cli = await resolveCli(options);
  if (cli.kind === 'missing') return undefined;
  return { command: [...cli.command.command, 'lsp'], cwd: cli.command.cwd };
}
