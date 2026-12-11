# Wiki content guide (for agents)

The in-game Wiki app renders one file: **`wiki.json`**. You never touch layout code. Add or edit content in the JSON, then check it.

```
node wiki/sync.js        # run from the prototype folder: validates wiki.json, embeds it in the HTML
```

Open `../home-android-auto.html`, click the WIKI app. Layout: left panel = search, then one section per category with its articles; right panel = the article (title, summary, then each `h` block starts a labelled section; paragraphs, list items, steps, callouts and table rows are rounded rows). Problems also print as `wiki:` warnings in the browser console.

## Rules

1. **Only write what the mod really does.** Read the source (`RealisticEMS/*.cs`, `UI/src/mods/*.tsx`) before writing a number, a rule or a name. Unsure → leave it out or add a `warn` callout saying it is unverified. Never invent mechanics.
2. Write for the player: short sentences, plain words, no code names.
3. One topic per article. Prefer several short articles that link to each other over one long one.
4. `id`s are lowercase-kebab (`bed-capacity`), unique, and never change once released (links use them).
5. Every piece of text is **localizable text** (below). Always provide `en`.

## File shape

```jsonc
{
  "version": 1,
  "categories": [ Category, ... ],
  "articles":   [ Article, ... ]
}
```

### Localizable text

Either a plain string (English only) or an object keyed by locale. `en` is required; other locales fall back to `en`.

```json
"title": { "en": "Bed capacity", "de": "Bettenkapazität" }
```

### Category

| field | type | notes |
|---|---|---|
| `id` | string | unique |
| `icon` | string | name of an icon in the page sprite: `Book Hospital Fire Shield Truck Phone Stats Dashboard Pin Cog Home Search Plus Up` |
| `color` | string | `#rrggbb`; becomes a tonal tile (Material 3), pick a mid-saturated color |
| `title`, `summary` | text | title is the section heading in the list |

### Article

| field | type | notes |
|---|---|---|
| `id` | string | unique |
| `category` | string | must match a category `id` |
| `title`, `summary` | text | summary = one sentence, shown in search results and under the title |
| `group` | text, optional | section heading above the article (default: the category title); articles with the same `group` sit together |
| `tags` | string[] | extra search words (synonyms players might type) |
| `related` | string[] | article ids, shown as chips at the bottom |
| `blocks` | Block[] | the content, in order |

### Blocks

| `type` | fields | renders as |
|---|---|---|
| `p` | `text` | paragraph |
| `h` | `text` | sub-heading |
| `list` | `items` (text[]), `ordered?` (bool) | bullet or numbered list |
| `steps` | `items` (text[]) | numbered circles, for procedures |
| `callout` | `variant` (`info` \| `tip` \| `warn`), `text` | highlighted box |
| `table` | `headers` (text[]), `rows` (text[][]) | table; every row has as many cells as `headers` |

### Inline formatting (inside any text)

| write | result |
|---|---|
| `**bold**` | bold |
| `*italic*` | italic |
| `` `code` `` | code chip (UI names, values) |
| `[[article-id]]` | link to another article, shows its title (broken ids fail validation) |

Plain text only otherwise: HTML is escaped.

## Minimal examples

```json
{ "id": "my-topic", "category": "basics",
  "title": { "en": "My topic" }, "summary": { "en": "One sentence." },
  "tags": ["synonym"], "related": ["call-lifecycle"],
  "blocks": [
    { "type": "p", "text": { "en": "Intro with a **bold** word and a link to [[call-lifecycle]]." } },
    { "type": "steps", "items": [ { "en": "First." }, { "en": "Second." } ] },
    { "type": "callout", "variant": "tip", "text": { "en": "A useful hint." } }
  ] }
```

## Adding something new

- **New article / category:** add the object, run `node wiki/sync.js`, fix what it reports.
- **New block type or icon:** this needs code (`WB` table and the sprite in `home-android-auto.html`, later the same in the mod). Do not fake it with HTML; ask the maintainer.
- **New language:** add the locale key next to `en` in the texts you translate. Untranslated texts fall back to English.

## Checklist before you finish

- [ ] `node wiki/sync.js` prints `wiki.json ok`
- [ ] every fact was checked against the mod source
- [ ] each article has a summary, 1+ tags, and links to related articles where sensible
- [ ] no placeholder numbers left (the sample articles in the file are placeholders: replace, don't copy)

## Cross-links with the settings page

- `settings` (top level of `wiki.json`) maps a setting id to its label in every language. An id is the C# property name in `Setting.cs`, and the same id is used in `SX` in `dashboard-preview/index.html`.
- An article lists the options it explains: `"settings": ["PoliceShift12h", "PoliceInjuryPermille"]`. The article then shows a Settings section whose rows open the settings page on that option.
- The Wiki button on an option's settings row links to every article that lists it (one button each when there are several).
- `node wiki/sync.js` fails if an article lists an unknown id, or if a labelled id is missing on the settings page. A new option in `Setting.cs` needs a row in `SX`, a label in `settings` and a place in an article.
