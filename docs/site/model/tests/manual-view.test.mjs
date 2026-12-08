import assert from 'node:assert/strict'
import { test } from 'node:test'
import { createElement } from 'react'
import { renderToStaticMarkup } from 'react-dom/server'
import manual from '../manual-view.mjs'

function renderDiagram(view, onCanvasClick) {
  let received
  function Original(props) {
    received = props
    return null
  }
  renderToStaticMarkup(createElement(manual.LikeC4Diagram, { Original, view, onCanvasClick, fitViewPadding: 8 }))
  return received
}

test('fits sequence actors and branch frames and reserves room for the inline explorer button', () => {
  const sequenceLayout = {
    bounds: { x: 0, y: 0, width: 100, height: 100 },
    actors: [{ x: 10, y: -10, width: 30, height: 20 }],
    subflows: [{ x: -51, y: 10, width: 80, height: 50 }],
    parallelAreas: [{ x: 10, y: 100, width: 60, height: 30 }],
    compounds: [{ x: 90, y: 20, width: 60, height: 50 }],
  }
  const view = { sequenceLayout }
  const inline = renderDiagram(view, () => {})
  assert.deepEqual(inline.view.sequenceLayout.bounds, { x: -51, y: -10, width: 201, height: 140 })
  assert.deepEqual(sequenceLayout.bounds, { x: 0, y: 0, width: 100, height: 100 })
  assert.deepEqual(inline.fitViewPadding, { x: 16, top: 16, bottom: 72 })

  const explorer = renderDiagram(view)
  assert.deepEqual(explorer.view.sequenceLayout.bounds, inline.view.sequenceLayout.bounds)
  assert.equal(explorer.fitViewPadding, 8)
})

test('preserves the original view and padding for a structural diagram', () => {
  const view = { id: 'dependencies' }
  const diagram = renderDiagram(view, () => {})
  assert.equal(diagram.view, view)
  assert.equal(diagram.fitViewPadding, 8)
})
