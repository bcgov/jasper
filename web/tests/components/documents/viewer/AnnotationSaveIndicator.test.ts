import AnnotationSaveIndicator from '@/components/documents/viewer/AnnotationSaveIndicator.vue';
import { shallowMount, VueWrapper } from '@vue/test-utils';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

const mountIndicator = (status: 'idle' | 'saving' | 'saved' | 'error') =>
  shallowMount(AnnotationSaveIndicator, {
    props: { status },
    global: {
      stubs: {
        VProgressCircular: {
          template: '<div class="progress-circular" />',
        },
      },
    },
  });

describe('AnnotationSaveIndicator.vue', () => {
  beforeEach(() => {
    vi.useFakeTimers();
  });

  afterEach(() => {
    vi.clearAllTimers();
    vi.useRealTimers();
  });

  it('renders no visible status while idle', () => {
    const wrapper = mountIndicator('idle');

    expect(
      wrapper.find('[data-testid="annotation-save-status"]').exists()
    ).toBe(false);
  });

  it('shows saving status and a progress indicator', () => {
    const wrapper = mountIndicator('saving');

    const status = wrapper.find('[data-testid="annotation-save-status"]');
    expect(status.exists()).toBe(true);
    expect(status.classes()).toContain('annotation-save-status--saving');
    expect(status.text()).toBe('Saving annotations...');
    expect(status.find('.progress-circular').exists()).toBe(true);
  });

  it('shows saved status and hides it after three seconds', async () => {
    const wrapper = mountIndicator('saved');

    let status = wrapper.find('[data-testid="annotation-save-status"]');
    expect(status.classes()).toContain('annotation-save-status--saved');
    expect(status.text()).toBe('Annotations saved');

    await vi.advanceTimersByTimeAsync(2999);
    status = wrapper.find('[data-testid="annotation-save-status"]');
    expect(status.exists()).toBe(true);

    await vi.advanceTimersByTimeAsync(1);
    status = wrapper.find('[data-testid="annotation-save-status"]');
    expect(status.exists()).toBe(false);
  });

  it('shows error status until the status changes', async () => {
    const wrapper = mountIndicator('error');

    const status = wrapper.find('[data-testid="annotation-save-status"]');
    expect(status.classes()).toContain('annotation-save-status--error');
    expect(status.text()).toBe('Annotations not saved');

    await wrapper.setProps({ status: 'idle' });
    expect(
      wrapper.find('[data-testid="annotation-save-status"]').exists()
    ).toBe(false);
  });

  it('cancels the saved timer when status changes', async () => {
    const wrapper = mountIndicator('saved');

    await vi.advanceTimersByTimeAsync(1000);
    await wrapper.setProps({ status: 'saving' });
    await vi.advanceTimersByTimeAsync(3000);

    const status = wrapper.find('[data-testid="annotation-save-status"]');
    expect(status.classes()).toContain('annotation-save-status--saving');
    expect(status.text()).toBe('Saving annotations...');
  });

  it('clears the saved timer when unmounted', () => {
    const wrapper: VueWrapper = mountIndicator('saved');

    expect(vi.getTimerCount()).toBe(1);
    wrapper.unmount();
    expect(vi.getTimerCount()).toBe(0);
  });
});
