// Builds the data folder of a version of the Windows program that had no sign-in, for the one test that needs it: the setup after an update.
//
// Those versions created an owner account without a password (role admin, IsLocalOwner) at the first start and kept all data there. The
// current program recognises it by that flag (src/Cv.Server/Controllers/SetupController.cs, `DesktopSetupStateAsync`) and offers to turn it
// into the first person account. The row is written into the test's own database while the program is NOT running; the product is not
// changed for this. Refused unless the folder is one the suite made itself (the marker file next to the data folder).
import { randomUUID } from 'node:crypto'
import { existsSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { dirname, join, relative, resolve, sep } from 'node:path'
import { DatabaseSync } from 'node:sqlite'
import { MARKER_FILE } from './guards'

interface Column {
  name: string
  type: string
  notnull: number
  dflt_value: string | null
  pk: number
}

/**
 * Inserts the legacy owner into the database of a program that was started once (so the schema exists) and is closed again.
 * Every NOT NULL column without a default that the account model gained later is named here; an unknown one stops the test with its name
 * instead of writing a guess.
 */
export function seedLegacyOwner(dataDir: string, displayName: string): void {
  const folder = resolve(dataDir)
  const inTemp = relative(resolve(tmpdir()), folder)
  if (inTemp.startsWith('..') || inTemp.split(sep).includes('..') || !existsSync(join(dirname(folder), MARKER_FILE))) {
    throw new Error(`Refusing to write into ${folder}: it is not a data folder made by the desktop suite.`)
  }
  const file = join(folder, 'app.db')
  if (!existsSync(file)) throw new Error(`${file} does not exist: start the program once on this folder first.`)

  const now = '2026-11-01 08:00:00'
  const values: Record<string, string | number | null> = {
    Id: randomUUID().toUpperCase(),
    Username: 'owner',
    NormalizedUsername: 'owner',
    DisplayName: displayName,
    Role: 'admin',
    PasswordHash: '',
    Disabled: 0,
    IsLocalOwner: 1,
    TotpEnabled: 0,
    Theme: 'system',
    DateFormat: 'auto',
    CreatedAt: now,
    UpdatedAt: now,
  }

  const db = new DatabaseSync(file)
  try {
    const columns = db.prepare('PRAGMA table_info("Users")').all() as unknown as Column[]
    if (columns.length === 0) throw new Error('The database has no Users table.')
    const unknown = columns.filter((column) => column.notnull === 1 && column.dflt_value === null && !(column.name in values)).map((column) => column.name)
    if (unknown.length > 0) throw new Error(`The Users table has required columns the test does not fill: ${unknown.join(', ')}. Add them to seedLegacyOwner.`)
    const names = Object.keys(values).filter((name) => columns.some((column) => column.name === name))
    db.prepare(`INSERT INTO "Users" (${names.map((name) => `"${name}"`).join(', ')}) VALUES (${names.map(() => '?').join(', ')})`).run(...names.map((name) => values[name] ?? null))
  } finally {
    db.close()
  }
}
