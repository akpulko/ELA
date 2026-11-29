import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';

const sourcePath = fileURLToPath(new URL('../index.html', import.meta.url));
const html = readFileSync(sourcePath, 'utf8');
const match = html.match(/^function protectConversationText\(role,text\)\{[^\r\n]*$/m);
assert.ok(match, 'Conversation protection helper must exist in index.html');
const protectConversationText = new Function(`${match[0]}; return protectConversationText;`)();

assert.equal(
  protectConversationText('user', 'Mein Passwort ist Beispiel-1234'),
  'Passwortangabe wurde geschützt.',
  'A directly stated password must not persist in browser history.',
);
assert.equal(
  protectConversationText('user', 'Mein Passwort lautet: Beispiel-1234'),
  'Passwortangabe wurde geschützt.',
  'A password written after „lautet:“ must not persist in browser history.',
);
assert.equal(
  protectConversationText('user', 'Speichere Zugangsdaten für Test: Benutzername: demo; Passwort: geheim'),
  'Zugangsdaten-Aktion (Inhalt geschützt)',
  'Credential commands must not persist in browser history.',
);
assert.equal(
  protectConversationText('assistant', 'Passwort: geheim'),
  'Zugangsdaten wurden auf ausdrückliche Nachfrage angezeigt.',
  'Assistant replies containing a password must not persist in browser history.',
);
assert.equal(
  protectConversationText('user', 'Wie ändere ich mein Passwort?'),
  'Wie ändere ich mein Passwort?',
  'An ordinary password question must remain intact.',
);
assert.equal(
  protectConversationText('user', 'Wie sichere ich Zugangsdaten in Obsidian?'),
  'Wie sichere ich Zugangsdaten in Obsidian?',
  'An ordinary credential topic must remain intact.',
);
assert.equal(
  protectConversationText('user', 'Am liebsten mag ich Steak medium rare.'),
  'Am liebsten mag ich Steak medium rare.',
  'Ordinary preferences must remain intact for ELA memory.',
);

console.log('7/7 Browser-Verlauf-Prüfungen bestanden.');
