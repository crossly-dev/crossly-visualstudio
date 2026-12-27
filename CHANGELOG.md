# Changelog

All notable changes to this project are documented here. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and versions follow [Semantic Versioning](https://semver.org/).

## [Unreleased]

### Changed

- Bundled `automation-recipe-v1.json` refreshed from https://crossly.net/schemas/: adds the `notify.basecamp` action and updates two hover descriptions.

## [0.1.2] - 2026-11-30

### Changed

- New extension identity for the first Visual Studio Marketplace listing.

## [0.1.1] - 2026-11-30

### Changed

- Display name is now "Crossly for Visual Studio", so the Visual Studio Marketplace listing gets its own name next to the VS Code extension.

## [0.1.0] - 2026-11-30

### Added

- Offline JSON Schema validation for Crossly automation recipes (`*.crossly-recipe.json`, `crossly-recipes/recipes/**/*.json`), recipe bundles (`*.crossly-recipes.json`, `crossly-recipes/recipes/all.json`) and workflow files (`*.crossly-workflow.json`), from the bundled `automation-recipe-v1.json`, `automation-recipe-bundle-v1.json` and `workflow-v1.json`. Errors show as squiggles and in the Error List while you type.
- "Did you mean" for mistyped trigger, condition and action types, config keys, recipe keys and enum values, with a light-bulb quick fix (Ctrl+.).
- Completion from the schemas: keys, every trigger, condition and action type, and const and enum values.
- Hover documentation for every trigger, condition and action type and its config keys, and for every key.
- Snippets: `crossly-recipe`, `crossly-recipe-condition`, `crossly-bundle`, `crossly-trigger`, `crossly-condition`, `crossly-action`, in the completion list and in Insert Snippet.
- **Tools > Crossly**: Open Crossly Docs, Create API Token, and Add Crossly MCP Server... (writes the `npx -y @crossly/mcp` server into the `.mcp.json` GitHub Copilot agent mode reads).

[0.1.2]: https://github.com/crossly-dev/crossly-visualstudio/releases/tag/v0.1.2
[0.1.1]: https://github.com/crossly-dev/crossly-visualstudio/releases/tag/v0.1.1
[0.1.0]: https://github.com/crossly-dev/crossly-visualstudio/releases/tag/v0.1.0
