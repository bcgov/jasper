import TruncatedText from '@/components/shared/TruncatedText.vue';
import { DOMWrapper, enableAutoUnmount, mount } from '@vue/test-utils';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { h } from 'vue';
// The distribution bundle loads the real tooltip without importing CSS in Node.
import { components, createVuetify } from 'vuetify/dist/vuetify.js';

const vuetify = createVuetify({
  components: { VTooltip: components.VTooltip },
  defaults: {
    VTooltip: { locationStrategy: null, scrollStrategy: 'none' },
  },
});
const mountOptions = {
  attachTo: document.body,
  global: { plugins: [vuetify] },
};
const fullText = `  Complete text ${'x'.repeat(300)}\nSecond line  `;
const getTooltipText = () =>
  new DOMWrapper(document.body).get(
    '[role="tooltip"] .truncated-text__content'
  );

enableAutoUnmount(afterEach);

describe('TruncatedText', () => {
  it.each([
    [undefined, '250px'],
    ['12rem', '12rem'],
  ])('renders the supplied text with maxWidth %s', (maxWidth, expected) => {
    const wrapper = mount(TruncatedText, {
      ...mountOptions,
      props: { text: fullText, maxWidth },
    });
    const button = wrapper.get('button');

    expect(button.element.textContent).toBe(fullText);
    expect(button.element.style.maxWidth).toBe(expected);
  });

  it('reveals the complete text on click and keeps it available while interacting with it', async () => {
    const wrapper = mount(TruncatedText, {
      ...mountOptions,
      props: { text: fullText },
    });
    const button = wrapper.get('button');

    await button.trigger('mouseenter');
    expect(getTooltipText().isVisible()).toBe(false);

    await button.trigger('click');
    const tooltipText = getTooltipText();
    expect(tooltipText.isVisible()).toBe(true);
    expect(tooltipText.element.textContent).toBe(fullText);

    await button.trigger('mouseleave');
    await tooltipText.trigger('click');
    expect(tooltipText.isVisible()).toBe(true);

    await button.trigger('keydown', { key: 'Escape' });
    expect(tooltipText.isVisible()).toBe(false);
  });

  it('provides a focusable native button and responds to a keyboard-generated click', async () => {
    const wrapper = mount(TruncatedText, {
      ...mountOptions,
      props: { text: 'Short text' },
    });
    const button = wrapper.get('button');

    button.element.focus();
    expect(document.activeElement).toBe(button.element);
    expect(button.attributes('type')).toBe('button');
    expect(getTooltipText().isVisible()).toBe(false);

    // The DOM test environment does not synthesize clicks from Enter or Space.
    await button.trigger('click', { detail: 0 });
    expect(getTooltipText().isVisible()).toBe(true);
    expect(getTooltipText().text()).toBe('Short text');
  });

  it('updates the activator and open tooltip when the props change', async () => {
    const wrapper = mount(TruncatedText, {
      ...mountOptions,
      props: { text: 'Original text' },
    });
    const button = wrapper.get('button');
    await button.trigger('click');

    await wrapper.setProps({ text: fullText, maxWidth: '180px' });

    expect(button.element.textContent).toBe(fullText);
    expect(button.element.style.maxWidth).toBe('180px');
    expect(getTooltipText().isVisible()).toBe(true);
    expect(getTooltipText().element.textContent).toBe(fullText);
  });

  it('renders empty text without an enabled activator', () => {
    const wrapper = mount(TruncatedText, {
      ...mountOptions,
      props: { text: '' },
    });
    const button = wrapper.get('button');

    expect(button.element.textContent).toBe('');
    expect(button.element.disabled).toBe(true);
    expect(getTooltipText().isVisible()).toBe(false);
  });

  it('opens the tooltip without passing the click to a parent', async () => {
    const onClick = vi.fn();
    const wrapper = mount(
      {
        render: () =>
          h('div', { onClick }, [h(TruncatedText, { text: fullText })]),
      },
      mountOptions
    );

    await wrapper.get('button').trigger('click');

    expect(getTooltipText().isVisible()).toBe(true);
    expect(onClick).not.toHaveBeenCalled();
  });

  it.each([
    ['Enter', 'Enter'],
    ['Space', ' '],
  ])('keeps %s activation from reaching the parent', async (_, key) => {
    const onKey = vi.fn();
    const wrapper = mount(
      {
        render: () =>
          h('div', { onKeydown: onKey, onKeyup: onKey }, [
            h(TruncatedText, { text: fullText }),
          ]),
      },
      mountOptions
    );
    const button = wrapper.get('button');

    await button.trigger('keydown', { key });
    await button.trigger('keyup', { key });

    expect(onKey).not.toHaveBeenCalled();
  });
});
