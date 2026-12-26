import test from 'node:test'
import assert from 'node:assert/strict'
import { generateFromSchema } from './api-contract-generator.mjs'

function makeSchema() {
  const ok = value => ({ '200': { description: 'OK', content: { 'application/json': { schema: value } } } })
  const tags = { $ref: '#/components/schemas/Tag' }
  const metric = { $ref: '#/components/schemas/Metric' }
  return {
    openapi: '3.0.1',
    info: { title: 'Contract Test', version: '1.0.0' },
    paths: {
      '/api/tags': { get: { operationId: 'listTags', responses: ok({ type: 'array', items: tags }) } },
      '/api/tags/page': { get: { operationId: 'pageTags', responses: ok({ type: 'object', properties: { items: { type: 'array', items: tags } } }) } },
      '/api/tags/{id}': { get: { operationId: 'getTag', responses: ok(tags) } },
      '/api/tags/export': { post: { operationId: 'exportTags', responses: ok({ type: 'string' }) } },
      '/api/v1/meta': { get: { operationId: 'getMeta', responses: ok({ type: 'object', properties: { apiVersion: { type: 'string' } } }) } },
      '/api/v1/metrics': { post: { operationId: 'postMetric', responses: ok(metric) } },
      '/api/v1/health': { get: { operationId: 'getHealth', responses: ok({ type: 'object', properties: { status: { type: 'string' } } }) } },
      '/api/v1/version': { get: { operationId: 'getVersion', responses: ok({ type: 'string' }) } }
    },
    components: {
      schemas: {
        Tag: {
          type: 'object',
          required: ['id', 'name'],
          properties: { id: { type: 'integer' }, name: { type: 'string' } }
        },
        Metric: {
          type: 'object',
          required: ['value'],
          properties: { value: { type: 'number' } }
        },
        Unused: { type: 'string' }
      }
    }
  }
}

test('generator emits deterministic split contracts and keeps the input schema unchanged', async () => {
  const schema = makeSchema()
  const original = JSON.stringify(schema)
  const first = await generateFromSchema(schema)
  const second = await generateFromSchema(schema)

  assert.equal(JSON.stringify(schema), original)
  assert.deepEqual([...first.entries()], [...second.entries()])
  assert.deepEqual(
    [...first.keys()].sort(),
    [
      'contract.ts',
      'generated/components.ts',
      'generated/domains/external-v1.ts',
      'generated/domains/tags.ts'
    ])

  const barrel = first.get('contract.ts')
  assert.match(barrel, /TagsPaths/)
  assert.match(barrel, /ExternalV1Paths/)
  assert.match(barrel, /export interface paths extends/)
  assert.match(barrel, /export interface operations extends/)

  const tags = first.get('generated/domains/tags.ts')
  assert.match(tags, /\/api\/tags/)
  assert.doesNotMatch(tags, /\/api\/v1\/meta/)
  assert.match(tags, /components\["schemas"\]\["Tag"\]/)

  const external = first.get('generated/domains/external-v1.ts')
  assert.match(external, /\/api\/v1\/meta/)
  assert.match(external, /\/api\/v1\/metrics/)
  assert.match(external, /components\["schemas"\]\["Metric"\]/)
  assert.doesNotMatch(external, /\/api\/tags/)

  // components.ts 是完整 OpenAPI schema 的超集，不能因为按域拆分而丢掉非当前域引用的类型。
  const components = first.get('generated/components.ts')
  assert.match(components, /Tag:/)
  assert.match(components, /Metric:/)
})

test('schema changes produce different generated output so drift checks can detect them', async () => {
  const base = makeSchema()
  const changed = makeSchema()
  changed.components.schemas.Tag.properties.revision = { type: 'integer' }
  changed.paths['/api/v1/capabilities'] = {
    get: {
      operationId: 'getCapabilities',
      responses: { '200': { description: 'OK', content: { 'application/json': { schema: { type: 'array', items: { type: 'string' } } } } } }
    }
  }

  const before = await generateFromSchema(base)
  const after = await generateFromSchema(changed)
  assert.notEqual(before.get('generated/components.ts'), after.get('generated/components.ts'))
  // 字段细节集中在 components.ts，域文件只引用 schema 名称，因此 Tag 字段变化不会改写 tags.ts。
  assert.equal(before.get('generated/domains/tags.ts'), after.get('generated/domains/tags.ts'))
  assert.notEqual(before.get('generated/domains/external-v1.ts'), after.get('generated/domains/external-v1.ts'))
})
