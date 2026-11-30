namespace Fractal.Companion.Protocol
{
	// A generated preset holds only the blocks it plays. A block that no scene engages and no modifier drives costs FM9 CPU
	// (the player's concern; not measured here) and is taken out, not left bypassed. Its record unit goes as the FM9 deletes
	// a block (Fm9PresetBodyBlockInserter.WithoutBlock, hardware-proven); then, where its whole column empties, the column
	// closes up and the next column's cables take the removed cells' own inputs, so the signal path is unchanged with no
	// shunt. Only a block sharing its column with a kept one becomes a shunt, since closing that column would move the kept
	// block's neighbours.
	public static class Fm9PresetChainCompactor
	{
		private const int PrefixBytes = 12;
		private const int GridOffset = 0x104;
		private const int GridCellSize = 4;
		private const int FirstShuntId = 1024;
		private static readonly string[] AlwaysKept = ["Input", "Output", "Amp", "Cab"];

		// Blocks that are bypassed in every scene and that no modifier drives. Input, Output, Amp and Cab always stay.
		public static IReadOnlyList<Fm9UploadedBlock> UnusedBlocks(Fm9UploadedPreset preset)
		{
			ArgumentNullException.ThrowIfNull(preset);
			IReadOnlySet<int> driven = Fm9PresetModifiers.TargetEffectIds(preset.Body);
			return preset.Blocks.Where(block => block.IsEditable && !AlwaysKept.Contains(block.BlockType) && !driven.Contains(block.EffectId) &&
				Enumerable.Range(1, Fm9UploadedPreset.SceneCount).All(scene => preset.GetSceneState(block, scene).Bypassed)).ToArray();
		}

		// The preset without its unused blocks; the same dump when every block plays.
		public static Fm9PresetDump WithoutUnusedBlocks(Fm9PresetDump dump)
		{
			ArgumentNullException.ThrowIfNull(dump);
			Fm9UploadedPreset preset = Fm9UploadedPreset.Read(dump);
			IReadOnlyList<Fm9UploadedBlock> unused = UnusedBlocks(preset);
			return unused.Count == 0 ? dump : Fm9PresetBodyEncoder.Reencode(dump, Without(preset.Body, unused.Select(block => block.EffectId).ToArray()));
		}

		public static byte[] Without(Fm9PresetBody body, IReadOnlyCollection<int> effectIds)
		{
			ArgumentNullException.ThrowIfNull(body);
			ArgumentNullException.ThrowIfNull(effectIds);
			HashSet<int> removed = [.. effectIds];
			Fm9PresetBlockRecord[] records = removed.Select(effectId => body.BlockRecords.SingleOrDefault(record => record.Offset >= PrefixBytes &&
					BitConverter.ToUInt16(body.Bytes.Span[(record.Offset - PrefixBytes)..]) == effectId)
				?? throw new InvalidDataException($"Block {effectId} has no record of its own.")).ToArray();
			if (removed.Any(effectId => body.GridCells.Count(cell => cell.EffectId == effectId) != 1))
				throw new InvalidOperationException("Every block to remove must sit in exactly one grid cell.");

			// Record units go from the last, so earlier offsets stay valid. The grid sits before every record.
			byte[] bytes = body.Bytes.ToArray();
			foreach (Fm9PresetBlockRecord record in records.OrderByDescending(record => record.Offset))
			{
				int start = record.Offset - PrefixBytes;
				bytes = [.. bytes.AsSpan(0, start), .. bytes.AsSpan(start + record.Length)];
			}

			int rows = body.Device.GridRows, columns = body.Device.GridColumns;
			(ushort Id, ushort Mask)[,] grid = new (ushort, ushort)[columns + 1, rows + 1];
			foreach (Fm9PresetGridCell cell in body.GridCells)
				grid[cell.Column, cell.Row] = ((ushort)(cell.EffectId ?? 0), cell.RouteMask);

			// Right to left, so closing a column never moves one still to be looked at.
			for (int column = columns; column >= 1; column--)
			{
				int[] occupied = Enumerable.Range(1, rows).Where(row => grid[column, row].Id != 0).ToArray();
				int[] going = occupied.Where(row => removed.Contains(grid[column, row].Id)).ToArray();
				if (going.Length == 0) continue;
				if (going.Length < occupied.Length)
				{
					foreach (int row in going)
						grid[column, row].Id = (ushort)Enumerable.Range(FirstShuntId, 1024).First(id => !Contains(grid, id));
					continue;
				}
				if (column < columns)
				{
					for (int row = 1; row <= rows; row++)
					{
						if (grid[column + 1, row].Id == 0) continue;
						ushort inputs = 0;
						for (int source = 1; source <= rows; source++)
							if ((grid[column + 1, row].Mask & (1 << (source - 1))) != 0)
								inputs |= grid[column, source].Mask;
						grid[column + 1, row].Mask = inputs;
					}
				}
				for (int shifted = column; shifted < columns; shifted++)
					for (int row = 1; row <= rows; row++)
						grid[shifted, row] = grid[shifted + 1, row];
				for (int row = 1; row <= rows; row++)
					grid[columns, row] = (0, 0);
			}

			for (int column = 1; column <= columns; column++)
			{
				for (int row = 1; row <= rows; row++)
				{
					int offset = GridOffset + (((column - 1) * rows + (row - 1)) * GridCellSize);
					BitConverter.TryWriteBytes(bytes.AsSpan(offset), grid[column, row].Id);
					BitConverter.TryWriteBytes(bytes.AsSpan(offset + sizeof(ushort)), grid[column, row].Mask);
				}
			}
			return bytes;
		}

		private static bool Contains((ushort Id, ushort Mask)[,] grid, int id)
		{
			foreach ((ushort Id, ushort Mask) cell in grid)
				if (cell.Id == id) return true;
			return false;
		}
	}
}
