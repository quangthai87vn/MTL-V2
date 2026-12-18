import test from 'node:test'
import assert from 'node:assert/strict'
import { compactProductSummary } from '../src/lib/productSummary.ts'

test('mobile sales cards put the original model above CPU, RAM, disk and graphics', () => {
  assert.deepEqual(compactProductSummary('MSI Gaming PL62 7RC | Core i5 7300HQ | Ram 8GB | SSD 256GB | Nvidia GeForce MX150 | 15.6 FHD'), {
    model:'MSI Gaming PL62 7RC', specs:'i5-7300HQ · RAM 8GB · SSD 256GB · MX150',
  })
  assert.deepEqual(compactProductSummary('HP Pavilion 15-eg0505TX | Core i5 1135G7 | Ram 8GB | Nvidia GeForce MX450 | SSD 512GB | 15.6 FHD'), {
    model:'HP Pavilion 15-eg0505TX', specs:'i5-1135G7 · RAM 8GB · SSD 512GB · MX450',
  })
})

test('PCs and laptops without dedicated GPUs never invent a graphics card', () => {
  assert.deepEqual(compactProductSummary('Dell OptiPlex 3020 | Core i5-4570 | RAM 8 GB | SSD 128 GB'), {
    model:'Dell OptiPlex 3020', specs:'i5-4570 · RAM 8GB · SSD 128GB',
  })
  assert.deepEqual(compactProductSummary('HP 240 G8 | Core i3 1005G1 | Ram 8GB | SSD 256GB | 14 inch FHD'), {
    model:'HP 240 G8', specs:'i3-1005G1 · RAM 8GB · SSD 256GB',
  })
  assert.deepEqual(compactProductSummary('[Like New] Acer Aspire Lite · i5-1334U · RAM 16GB · SSD 512GB'), {
    model:'[Like New] Acer Aspire Lite', specs:'i5-1334U · RAM 16GB · SSD 512GB',
  })
})

test('retain known DDR generation, multiple disks and VRAM', () => {
  assert.deepEqual(compactProductSummary('PC Gaming | AMD Ryzen 5 5600X | RAM 16 GB DDR4 | SSD 512 GB NVMe | HDD 1 TB | RTX 3060 Ti 8 GB'), {
    model:'PC Gaming', specs:'Ryzen 5 5600X · RAM 16GB DDR4 · SSD 512GB NVMe · HDD 1TB · RTX 3060 Ti 8GB',
  })
})

test('free text, accessory sales, ambiguous and mixed product notes are left untouched', () => {
  for (const text of [null, undefined, '', 'Gọi trước khi giao', 'Màn hình | 27 inch FHD | IPS',
    'Laptop | RAM 8GB | SSD 128GB', 'HP | i5-4570 | SSD 128GB | Giao sau 17h',
    'HP | i5-4570 | SSD 128GB + Chuột', 'HP | i5-4570 | RAM 4GB | i7-12700H',
    'HP | i5-4570 | SSD 128GB\nĐã giao sạc', 'HP | i5-4570 | 15.6 FHD',
    'HP | i5-4570 | RAM 8GB | 15.6 FHD gọi khách', 'HP | i5-4570 | RAM 8GB |']) {
    assert.equal(compactProductSummary(text), null)
  }
})
