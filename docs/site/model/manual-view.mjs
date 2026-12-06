import { createElement } from 'react'
import { defineCustomComponents } from 'likec4/react'

export default defineCustomComponents(({ wrap }) => ({
  LikeC4View: wrap(({ Original, ...props }) => createElement(Original, {
    ...props,
    injectFontCss: false,
    keepAspectRatio: false,
    style: { height: 'clamp(22rem, 55vh, 38rem)' },
    mantineTheme: { fontFamily: 'Manrope, sans-serif' },
  })),
}))
