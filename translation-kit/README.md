# Translating Realistic EMS

Thanks for helping translate the mod. There is one file to fill in: `en-template.json`.

## What to do

1. Open `en-template.json` in any text editor (VS Code, Notepad++ or similar).
2. Each line has the English text on the left (the key) and an empty value on the right (`""`).
3. Type your translation between the quotes on the right. Example:

   ```json
   "Yes": "Oui",
   ```

4. Save the file under the name for your language:
   - French: `fr.json`
   - Spanish: `es.json`
   - Other languages: tell us first, so we can add support for them.
5. Send the saved file back.

## Rules

- **Do not change the English text on the left.** It is the lookup key. If you change it, the mod shows English for that line.
- **Keep the JSON valid.** Every line except the last one ends with a comma. Keep the quotes around every key and value.
- **Escape quotes inside a translation** with a backslash: `\"`. Avoid line breaks.
- **Keep the same punctuation and spacing style** as the English, including leading spaces like `" · new road"`.
- **If you are not sure about a line, delete the whole line** (key and value). The mod then shows the English text for it. Do not leave the value empty, because an empty value shows as blank text in the game.
- **Keep abbreviations and codes** (like `AMB`, `09-E-01`, `AGR`) unless you have a standard local equivalent.
- **Medical and dispatch terms** follow your local EMS usage where one exists. Keep text in capitals if the English is in capitals.
- **Length:** keep translations short where the English is short. Buttons and labels have limited space in the game.

## Context

- There are 948 lines.
- Many lines are short UI labels, button text, and dispatch call descriptions (for example, `"Abdominal pain"`).
- Some lines are full sentences used in confirmation messages or the report.

## Questions

If a line is unclear, leave it empty or ask us. Do not guess the meaning of a medical code.
