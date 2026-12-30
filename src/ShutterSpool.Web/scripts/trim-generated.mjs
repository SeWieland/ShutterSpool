import { readFileSync, writeFileSync } from 'node:fs'

const client = process.argv[2]
if (client && client !== 'operations') throw new Error('Unknown client')
const files = client === 'operations'
    ? ['operationsClient.ts', 'dashboard/index.ts', 'models/index.ts', 'provision/index.ts']
        .map(file => new URL(`../../ShutterSpool.Operations.Web/app/api/${file}`, import.meta.url))
    : [new URL('../app/api/shutterSpoolClient.ts', import.meta.url)]

for (const file of files) {
    const source = readFileSync(file, 'utf8').replace(/(?<![\t ])[\t ]+\r?\n/g, '\n')
    writeFileSync(file, client === 'operations' ? source.replace('/* eslint-disable */', '') : source)
}
